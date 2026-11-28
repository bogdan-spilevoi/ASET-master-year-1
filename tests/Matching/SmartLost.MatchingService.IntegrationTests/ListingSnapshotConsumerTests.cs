using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using SmartLost.BuildingBlocks.Application.Outbox;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Domain.Entities;
using SmartLost.MatchingService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

/// <summary>
/// The real Matching API host consumes snapshots that the Listings Outbox publisher sends through RabbitMQ and
/// applies them to the pgvector PostgreSQL projection.
/// </summary>
public sealed class ListingSnapshotConsumerTests(ListingSnapshotBroker broker) : IClassFixture<ListingSnapshotBroker>
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task PublishedSnapshotIsProjectedOnceAndADuplicateDeliveryChangesNothing()
    {
        await using MatchingHost host = new(broker);
        host.Start();
        ListingSearchSnapshot published = Snapshot(sequence: 1, eligible: true);
        OutboxEnvelope envelope = Envelope(published);
        await broker.Publisher.PublishAsync(envelope, CancellationToken.None);
        await host.WaitForHandledAsync(published.ListingId, 1);
        SearchListing projected = await ReadAsync(published.ListingId);
        Assert.Equal((published.OwnerId, ListingType.Found, 1L, 3, true), (projected.AuthorId, projected.Type, projected.ChangeSequence, projected.SourceRevision, projected.Eligible));
        Assert.Equal((published.CurrentPhotoId, published.CurrentPhotoRevision), (projected.CurrentPhotoId, projected.CurrentPhotoRevision));
        Assert.Equal(["bag", "wallet"], projected.CategoryKeys.Order(StringComparer.Ordinal));
        Assert.Equal((new DateOnly(2026, 11, 20), "Library", "brown"), (projected.OccurredOn, projected.Location, projected.Colour));
        string version = await RowVersionAsync(published.ListingId);

        // An Outbox retry after an uncertain acknowledgement republishes the same message ID.
        await broker.Publisher.PublishAsync(envelope, CancellationToken.None);
        await host.WaitForHandledAsync(published.ListingId, 2);
        Assert.Equal(version, await RowVersionAsync(published.ListingId));
        Assert.Equal(["Applied", "Stale"], host.Outcomes(published.ListingId));
    }

    [Fact]
    public async Task OutOfOrderDeliveryAndARacingBackfillNeverMakeAWithdrawnListingSearchable()
    {
        await using MatchingHost first = new(broker);
        first.Start();
        // The withdrawal (2) arrives before the backfill snapshot it raced with (1); another listing gets the reverse order.
        ListingSearchSnapshot backfilled = Snapshot(sequence: 1, eligible: true);
        await broker.Publisher.PublishAsync(Envelope(backfilled with
        {
            ChangeSequence = 2,
            SourceRevision = 3,
            Eligible = false
        }), CancellationToken.None);
        await broker.Publisher.PublishAsync(Envelope(backfilled, ListingSearchSnapshot.BackfillMessageId(backfilled.ListingId, 1)), CancellationToken.None);
        ListingSearchSnapshot inOrder = Snapshot(sequence: 1, eligible: true);
        await broker.Publisher.PublishAsync(Envelope(inOrder, ListingSearchSnapshot.BackfillMessageId(inOrder.ListingId, 1)), CancellationToken.None);
        await broker.Publisher.PublishAsync(Envelope(inOrder with
        {
            ChangeSequence = 2,
            Eligible = false
        }), CancellationToken.None);
        await first.WaitForHandledAsync(backfilled.ListingId, 2);
        await first.WaitForHandledAsync(inOrder.ListingId, 2);
        Assert.Equal(["Applied", "Stale"], first.Outcomes(backfilled.ListingId));
        Assert.Equal(["Applied", "Applied"], first.Outcomes(inOrder.ListingId));
        foreach (Guid id in new[] { backfilled.ListingId, inOrder.ListingId })
        {
            SearchListing projected = await ReadAsync(id);
            Assert.Equal((2L, false), (projected.ChangeSequence, projected.Eligible));
        }

        // Two API replicas consume shuffled lifecycle snapshots for one listing; the newest (40) is a withdrawal.
        await using MatchingHost second = new(broker);
        second.Start();
        ListingSearchSnapshot churn = Snapshot(sequence: 1, eligible: true);
        foreach (int sequence in Enumerable.Range(1, 40).OrderBy(_ => Random.Shared.Next()))
        {
            await broker.Publisher.PublishAsync(Envelope(churn with
            {
                ChangeSequence = sequence,
                Eligible = sequence < 40 && sequence % 3 != 0
            }),
                CancellationToken.None);
        }

        await MatchingHost.WaitForHandledAsync([first, second], churn.ListingId, 40);
        SearchListing churned = await ReadAsync(churn.ListingId);
        Assert.Equal((40L, false), (churned.ChangeSequence, churned.Eligible));
    }

    [Fact]
    public async Task DeliveryIsAcknowledgedOnlyAfterTheProjectionCommits()
    {
        FailFirstProjectionWrite failure = new();
        await using MatchingHost host = new(broker, failure);
        host.Start();
        ListingSearchSnapshot published = Snapshot(sequence: 1, eligible: true);
        await broker.Publisher.PublishAsync(Envelope(published), CancellationToken.None);
        await host.WaitForHandledAsync(published.ListingId, 1);
        Assert.Equal(1, failure.Failures);
        Assert.True(host.Retried);
        Assert.Equal((1L, true), ((await ReadAsync(published.ListingId)).ChangeSequence, (await ReadAsync(published.ListingId)).Eligible));
        Assert.Equal(["Applied"], host.Outcomes(published.ListingId));
    }

    [Fact]
    public async Task UnprocessableMessagesAreRejectedAndUnacceptableValuesStayIneligible()
    {
        await using MatchingHost host = new(broker);
        host.Start();
        await broker.Publisher.PublishAsync(new OutboxEnvelope(Guid.NewGuid(), ListingSearchSnapshot.RoutingKey, 1,
            "{\"listingId\":\"not-a-guid\"}", DateTimeOffset.UtcNow), CancellationToken.None);
        await broker.Publisher.PublishAsync(Envelope(Snapshot(sequence: 0, eligible: true)), CancellationToken.None);
        await host.WaitForRejectedAsync(2);

        ListingSearchSnapshot eligible = Snapshot(sequence: 1, eligible: true);
        await broker.Publisher.PublishAsync(Envelope(eligible), CancellationToken.None);
        await host.WaitForHandledAsync(eligible.ListingId, 1);
        await broker.Publisher.PublishAsync(Envelope(eligible with
        {
            ChangeSequence = 2,
            Colour = new string('x', 60)
        }), CancellationToken.None);
        await broker.Publisher.PublishAsync(Envelope(eligible), CancellationToken.None);
        await host.WaitForHandledAsync(eligible.ListingId, 3);
        SearchListing projected = await ReadAsync(eligible.ListingId);
        Assert.Equal((2L, false, "brown"), (projected.ChangeSequence, projected.Eligible, projected.Colour));
        Assert.Equal(["Applied", "Suppressed", "Stale"], host.Outcomes(eligible.ListingId));
    }

    private async Task<SearchListing> ReadAsync(Guid listingId)
    {
        await using MatchingDbContext context = new(new DbContextOptionsBuilder<MatchingDbContext>().UseNpgsql(broker.Database.GetConnectionString()).Options);
        return await context.SearchListings.AsNoTracking().SingleAsync(listing => listing.Id == listingId);
    }

    private async Task<string> RowVersionAsync(Guid listingId)
    {
        await using var connection = new NpgsqlConnection(broker.Database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT xmin::text FROM \"SearchListings\" WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", listingId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static ListingSearchSnapshot Snapshot(long sequence, bool eligible)
    {
        return new ListingSearchSnapshot(Guid.NewGuid(), Guid.NewGuid(), ListingType.Found, new DateOnly(2026, 11, 20), 3, sequence,
            Guid.NewGuid(), 1, eligible, ["Wallet", "bag"], "Brown", ["zip"], "Library");
    }

    private static OutboxEnvelope Envelope(ListingSearchSnapshot snapshot, Guid? id = null)
    {
        return new OutboxEnvelope(id ?? Guid.NewGuid(), ListingSearchSnapshot.RoutingKey, ListingSearchSnapshot.Version,
            JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web), DateTimeOffset.UtcNow);
    }

    /// <summary>The Development API host with only the snapshot consumer enabled and its log events captured.</summary>
    private sealed class MatchingHost(ListingSnapshotBroker broker, IInterceptor? interceptor = null) : WebApplicationFactory<Program>
    {
        private readonly CapturedLogs _logs = new();

        public bool Retried => _logs.Events.Any(entry => entry.Id == 1140);

        public void Start()
        {
            _ = Services;
        }

        public string[] Outcomes(Guid listingId)
        {
            return [.. _logs.Events.Where(entry => entry.Id == 1530 && entry.Message.Contains(listingId.ToString(), StringComparison.Ordinal))
                .Select(entry => entry.Message.Split(": ")[^1].TrimEnd('.'))];
        }

        public Task WaitForHandledAsync(Guid listingId, int count)
        {
            return WaitForHandledAsync([this], listingId, count);
        }

        public static async Task WaitForHandledAsync(MatchingHost[] hosts, Guid listingId, int count)
        {
            await Until(() => hosts.Sum(host => host.Outcomes(listingId).Length) >= count, $"{count} handled snapshots for {listingId}");
        }

        public Task WaitForRejectedAsync(int count)
        {
            return Until(() => _logs.Events.Count(entry => entry.Id == 1531) >= count, $"{count} rejected messages");
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(broker.Settings()));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(broker.Settings()));
            builder.ConfigureLogging(logging => logging.AddProvider(_logs));
            builder.ConfigureTestServices(services =>
            {
                if (interceptor is not null)
                {
                    services.RemoveAll<DbContextOptions<MatchingDbContext>>();
                    services.RemoveAll<IDbContextOptionsConfiguration<MatchingDbContext>>();
                    services.AddDbContext<MatchingDbContext>(options => options.UseNpgsql(broker.Database.GetConnectionString()).AddInterceptors(interceptor));
                }
            });
        }

        private static async Task Until(Func<bool> condition, string description)
        {
            DateTime deadline = DateTime.UtcNow + _wait;
            while (!condition())
            {
                Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for " + description + ".");
                await Task.Delay(50);
            }
        }
    }

    private sealed class CapturedLogs : ILoggerProvider
    {
        public ConcurrentQueue<(int Id, string Message)> Events { get; } = new();

        public ILogger CreateLogger(string categoryName)
        {
            return new Logger(Events);
        }

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<(int Id, string Message)> events) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull
            {
                return null;
            }

            public bool IsEnabled(LogLevel logLevel)
            {
                return true;
            }

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (eventId.Id is 1140 or 1530 or 1531)
                {
                    events.Enqueue((eventId.Id, formatter(state, exception)));
                }
            }
        }
    }

    /// <summary>Fails the first projection statement, as a database outage would, before anything commits.</summary>
    private sealed class FailFirstProjectionWrite : DbCommandInterceptor
    {
        private int _failures;

        public int Failures => Volatile.Read(ref _failures);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"SearchListings\"", StringComparison.Ordinal) &&
                Interlocked.CompareExchange(ref _failures, 1, 0) == 0)
            {
                throw new InvalidOperationException("Simulated database outage.");
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
