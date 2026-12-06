using System.Data.Common;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;
using SmartLost.BuildingBlocks.Application.Outbox;
using SmartLost.BuildingBlocks.Application.Transactions;
using SmartLost.BuildingBlocks.Infrastructure.Outbox;
using SmartLost.BuildingBlocks.Messaging.RabbitMq;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Enums;
using SmartLost.ListingsService.Infrastructure.Outbox;
using SmartLost.ListingsService.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using Xunit;

namespace SmartLost.ListingsService.IntegrationTests;

/// <summary>Listings side of the search snapshot contract on real PostgreSQL 16 and RabbitMQ.</summary>
public sealed class ListingSnapshotIntegrationTests
{
    [Fact]
    public async Task SnapshotsCommitOnlyWithTheirChangeAndReachTheMatchingQueue()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(3));
        CancellationToken token = timeout.Token;
        await using PostgreSqlContainer database = Database();
        IContainer rabbit = Rabbit();
        await using (rabbit)
        {
            await Task.WhenAll(database.StartAsync(token), rabbit.StartAsync(token));
            DbContextOptions<ListingsDbContext> options = Options(database);
            Listing lost = Open(ListingType.Lost, withPhoto: true);
            Listing found = Open(ListingType.Found, category: lost.Categories.Single().Category);
            await using (ListingsDbContext seed = new(options))
            {
                await seed.Database.MigrateAsync(token);
                seed.AddRange(lost, found);
                await seed.SaveChangesAsync(token);
            }

            // A rolled-back reservation stages nothing.
            await using (ListingsDbContext context = new(options))
            {
                ListingsUnitOfWork unitOfWork = new(context);
                await using ITransaction transaction = await unitOfWork.BeginTransactionAsync(token);
                await Accept(context, lost.Id, found.Id, token);
                await unitOfWork.SaveChangesAsync(token);
                await transaction.RollbackAsync(token);
            }

            Assert.Equal(2, await CountSnapshotsAsync(options, token));
            await using (ListingsDbContext context = new(options))
            {
                ListingsUnitOfWork unitOfWork = new(context);
                await using ITransaction transaction = await unitOfWork.BeginTransactionAsync(token);
                await Accept(context, lost.Id, found.Id, token);
                await unitOfWork.SaveChangesAsync(token);
                await transaction.CommitAsync(token);
            }

            ServiceCollection services = new();
            services.AddRabbitMqOutboxPublisher(BrokerSettings(rabbit));
            await using ServiceProvider provider = services.BuildServiceProvider();
            await using (ListingsDbContext context = new(options))
            {
                OutboxProcessor<ListingsDbContext> processor = new(context, provider.GetRequiredService<IOutboxMessagePublisher>(),
                    Microsoft.Extensions.Options.Options.Create(new OutboxOptions()), TimeProvider.System,
                    NullLogger<OutboxProcessor<ListingsDbContext>>.Instance);
                Assert.Equal(6, await processor.ProcessBatchAsync(token));
            }

            var factory = (ConnectionFactory)provider.GetRequiredService<IConnectionFactory>();
            await using IConnection connection = await factory.CreateConnectionAsync(token);
            await using IChannel channel = await connection.CreateChannelAsync(cancellationToken: token);
            List<ListingSearchSnapshot> delivered = [];
            while (await channel.BasicGetAsync(ListingSearchSnapshot.Queue, true, token) is { } message)
            {
                Assert.Equal(ListingSearchSnapshot.RoutingKey, message.RoutingKey);
                OutboxEnvelope envelope = JsonSerializer.Deserialize<OutboxEnvelope>(message.Body.Span, JsonSerializerOptions.Web)!;
                Assert.Equal(ListingSearchSnapshot.Version, envelope.Version);
                delivered.Add(JsonSerializer.Deserialize<ListingSearchSnapshot>(envelope.Payload, JsonSerializerOptions.Web)!);
            }

            Assert.Equal(6, delivered.Count);
            ListingSearchSnapshot reservedLost = Assert.Single(delivered, item => item.ListingId == lost.Id && item.ChangeSequence == 3);
            Assert.False(reservedLost.Eligible);
            Assert.Equal((lost.Photo!.Id, lost.AuthorId, ListingType.Lost), (reservedLost.CurrentPhotoId!.Value, reservedLost.OwnerId, reservedLost.Type));
            Assert.Equal(["bag"], reservedLost.CategoryKeys);
            Assert.True(Assert.Single(delivered, item => item.ListingId == found.Id && item.ChangeSequence == 1).Eligible);
            Assert.True(Assert.Single(delivered, item => item.ListingId == found.Id && item.ChangeSequence == 2).Eligible);
            Assert.False(Assert.Single(delivered, item => item.ListingId == found.Id && item.ChangeSequence == 3).Eligible);
        }
    }

    [Fact]
    public async Task BackfillRacingAWithdrawalLabelsEachSnapshotWithTheStateItRead()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
        CancellationToken token = timeout.Token;
        await using PostgreSqlContainer database = Database();
        await database.StartAsync(token);
        DbContextOptions<ListingsDbContext> plain = Options(database);
        Listing listing = Open(ListingType.Found);
        await using (ListingsDbContext seed = new(plain))
        {
            await seed.Database.MigrateAsync(token);
            seed.Add(listing);
            await seed.SaveChangesAsync(token);
            await seed.OutboxMessages.ExecuteDeleteAsync(token);
        }

        // The withdrawal commits after the backfill read the Open listing and before it writes its Outbox row.
        WithdrawBeforeFirstOutboxInsert interceptor = new(async () =>
        {
            await using ListingsDbContext context = new(plain);
            ListingsUnitOfWork unitOfWork = new(context);
            await using ITransaction transaction = await unitOfWork.BeginTransactionAsync(token);
            Listing loaded = await new ListingLifecycleStore(context).GetOpenAsync(listing.Id, token);
            loaded.Withdraw(loaded.AuthorId, loaded.Revision);
            await unitOfWork.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        });
        DbContextOptions<ListingsDbContext> intercepted = new DbContextOptionsBuilder<ListingsDbContext>()
            .UseNpgsql(database.GetConnectionString()).AddInterceptors(interceptor).Options;
        await using (ListingsDbContext context = new(intercepted))
        {
            Assert.Equal(new ListingSnapshotBackfillResult(1, 1), await new ListingSnapshotBackfill(context, TimeProvider.System).RunAsync(10, token));
        }

        Assert.True(interceptor.Fired);
        ListingSearchSnapshot[] snapshots = await SnapshotsAsync(plain, token);
        ListingSearchSnapshot backfilled = Assert.Single(snapshots, item => item.ChangeSequence == 1);
        ListingSearchSnapshot withdrawn = Assert.Single(snapshots, item => item.ChangeSequence == 2);
        Assert.True(backfilled.Eligible);
        Assert.False(withdrawn.Eligible);
        Assert.False(snapshots.MaxBy(item => item.ChangeSequence)!.Eligible);

        // A rerun stages the newer sequence once; a further rerun stages nothing.
        await using (ListingsDbContext context = new(plain))
        {
            ListingSnapshotBackfill backfill = new(context, TimeProvider.System);
            Assert.Equal(new ListingSnapshotBackfillResult(1, 1), await backfill.RunAsync(10, token));
            Assert.Equal(new ListingSnapshotBackfillResult(1, 0), await backfill.RunAsync(10, token));
        }

        ListingSearchSnapshot[] rerun = await SnapshotsAsync(plain, token);
        Assert.Equal(3, rerun.Length);
        Assert.All(rerun.Where(item => item.ChangeSequence == 2), item => Assert.False(item.Eligible));
    }

    [Fact]
    public async Task MigrationDerivesMatchingAvailabilityFromExistingDecisions()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
        CancellationToken token = timeout.Token;
        await using PostgreSqlContainer database = Database();
        await database.StartAsync(token);
        DbContextOptions<ListingsDbContext> options = Options(database);
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        await using (ListingsDbContext context = new(options))
        {
            string preceding = context.Database.GetMigrations().Single(name => name.EndsWith("_AddPhotoPayloads", StringComparison.Ordinal));
            await context.GetService<IMigrator>().MigrateAsync(preceding, token);
            for (int index = 0; index < ids.Length; index++)
            {
                int type = index % 2;
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "Listings" ("Id", "AuthorId", "Type", "Title", "Description", "Location", "OccurredOn", "Traits", "State", "Revision", "ChangeSequence")
                    VALUES ({ids[index]}, {Guid.NewGuid()}, {type}, 'Bag', 'Blue', 'Library', {new DateOnly(2026, 11, 1)}, {Array.Empty<string>()}, 1, 1, 1)
                    """, token);
            }

            // Accepted pair 0/1, confirmed pair 2/3, listing 4 has only an invalidated decision.
            await InsertDecisionAsync(context, ids[0], ids[1], 1, token);
            await InsertDecisionAsync(context, ids[2], ids[3], 3, token);
            await InsertDecisionAsync(context, ids[4], ids[1], 4, token);
            await context.Database.MigrateAsync(token);
        }

        await using ListingsDbContext verification = new(options);
        Dictionary<Guid, MatchingAvailability> availability = await verification.Listings.AsNoTracking()
            .ToDictionaryAsync(item => item.Id, item => item.MatchingAvailability, token);
        Assert.Equal([MatchingAvailability.Reserved, MatchingAvailability.Reserved, MatchingAvailability.Consumed,
            MatchingAvailability.Consumed, MatchingAvailability.Available], ids.Select(id => availability[id]));
    }

    private static Task<int> InsertDecisionAsync(ListingsDbContext context, Guid lost, Guid found, int state, CancellationToken token)
    {
        return context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "MatchDecisions" ("Id", "LostListingId", "FoundListingId", "LostRevision", "FoundRevision", "State")
            VALUES ({Guid.NewGuid()}, {lost}, {found}, 1, 1, {state})
            """, token);
    }

    private static async Task Accept(ListingsDbContext context, Guid lostId, Guid foundId, CancellationToken token)
    {
        ListingLifecycleStore store = new(context);
        Listing lost = await store.GetOpenAsync(lostId, token);
        Listing found = await store.GetOpenAsync(foundId, token);
        var decision = MatchDecision.CreateSuggested(lost, found);
        decision.Request(lost.AuthorId, DateTime.UtcNow);
        decision.Respond(decision.FoundListing.AuthorId, DateTime.UtcNow, true);
        store.Add(decision);
    }

    private static async Task<int> CountSnapshotsAsync(DbContextOptions<ListingsDbContext> options, CancellationToken token)
    {
        await using ListingsDbContext context = new(options);
        return await context.OutboxMessages.CountAsync(message => message.Type == ListingSearchSnapshot.RoutingKey, token);
    }

    private static async Task<ListingSearchSnapshot[]> SnapshotsAsync(DbContextOptions<ListingsDbContext> options, CancellationToken token)
    {
        await using ListingsDbContext context = new(options);
        List<string> payloads = await context.OutboxMessages.AsNoTracking()
            .Where(message => message.Type == ListingSearchSnapshot.RoutingKey).Select(message => message.Payload).ToListAsync(token);
        return [.. payloads.Select(payload => JsonSerializer.Deserialize<ListingSearchSnapshot>(payload, JsonSerializerOptions.Web)!)];
    }

    private static DbContextOptions<ListingsDbContext> Options(PostgreSqlContainer database)
    {
        return new DbContextOptionsBuilder<ListingsDbContext>().UseNpgsql(database.GetConnectionString()).Options;
    }

    private static PostgreSqlContainer Database()
    {
        return new PostgreSqlBuilder("postgres:16-alpine").WithDatabase("listings_snapshot_tests").WithUsername("snapshot_tests")
            .WithPassword("test-only-database-password").Build();
    }

    private static IContainer Rabbit()
    {
        return new ContainerBuilder("rabbitmq:4.4.0-management")
            .WithEnvironment("RABBITMQ_DEFAULT_USER", "snapshot_tests")
            .WithEnvironment("RABBITMQ_DEFAULT_PASS", "test-only-rabbit-password")
            .WithEnvironment("RABBITMQ_SERVER_ADDITIONAL_ERL_ARGS", "+S 2:2 +A 4")
            .WithPortBinding(5672, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(5672)).Build();
    }

    private static IConfiguration BrokerSettings(IContainer rabbit)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RabbitMq:HostName"] = rabbit.Hostname,
            ["RabbitMq:Port"] = rabbit.GetMappedPublicPort(5672).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RabbitMq:UserName"] = "snapshot_tests",
            ["RabbitMq:Password"] = "test-only-rabbit-password",
            ["RabbitMq:Exchange"] = "smartlost.events",
            ["RabbitMq:ConnectionTimeout"] = "00:00:05",
            ["RabbitMq:Bindings:" + ListingSearchSnapshot.Queue + ":0"] = ListingSearchSnapshot.RoutingKey
        }).Build();
    }

    private static Listing Open(ListingType type, bool withPhoto = false, Category? category = null)
    {
        var owner = Guid.NewGuid();
        var listing = Listing.CreateDraft(owner, type);
        if (withPhoto)
        {
            listing.ReplacePhoto(owner, listing.Revision, Photo.Create("drafts/photo", "image/png", 12));
        }

        listing.UpdateDetails(owner, listing.Revision, "Bag", "Blue bag", "Library", new DateOnly(2026, 11, 1), DateTime.UtcNow);
        listing.AddCategory(owner, listing.Revision, category ?? Category.Create("bag"));
        listing.Publish(owner, listing.Revision, DateTime.UtcNow);
        return listing;
    }

    /// <summary>Runs a concurrent withdrawal once, just before the backfill writes its first Outbox row.</summary>
    private sealed class WithdrawBeforeFirstOutboxInsert(Func<Task> withdraw) : DbCommandInterceptor
    {
        public bool Fired
        {
            get; private set;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Fired && command.CommandText.Contains("INSERT INTO \"OutboxMessages\"", StringComparison.Ordinal))
            {
                Fired = true;
                await withdraw();
            }

            return await base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
