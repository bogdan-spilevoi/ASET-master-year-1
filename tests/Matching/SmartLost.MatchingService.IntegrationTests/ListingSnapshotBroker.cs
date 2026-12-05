using System.Globalization;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SmartLost.BuildingBlocks.Application.Outbox;
using SmartLost.BuildingBlocks.Messaging.RabbitMq;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

/// <summary>One migrated pgvector database and one RabbitMQ broker, shared by the snapshot consumer tests.</summary>
public sealed class ListingSnapshotBroker : IAsyncLifetime
{
    public const string Exchange = "smartlost.events";
    private const string RabbitUser = "snapshot_tests";
    private const string RabbitPassword = "test-only-rabbit-password";

    private ServiceProvider? _publisher;

    public PostgreSqlContainer Database
    {
        get;
    } = new PostgreSqlBuilder(MatchingPostgreSqlImages.Current)
        .WithDatabase("matching_snapshot_tests").WithUsername("matching_tests").WithPassword("test-only-database-password").Build();

    public IContainer Rabbit
    {
        get;
    } = new ContainerBuilder("rabbitmq:4.4.0-management")
        .WithEnvironment("RABBITMQ_DEFAULT_USER", RabbitUser)
        .WithEnvironment("RABBITMQ_DEFAULT_PASS", RabbitPassword)
        .WithEnvironment("RABBITMQ_SERVER_ADDITIONAL_ERL_ARGS", "+S 2:2 +A 4")
        .WithPortBinding(5672, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(5672)).Build();

    /// <summary>The same confirmed publisher the Listings Outbox worker uses.</summary>
    public IOutboxMessagePublisher Publisher => _publisher!.GetRequiredService<IOutboxMessagePublisher>();

    public async Task InitializeAsync()
    {
        await Task.WhenAll(Database.StartAsync(), Rabbit.StartAsync());
        await using MatchingDbContext context = new(new DbContextOptionsBuilder<MatchingDbContext>().UseNpgsql(Database.GetConnectionString()).Options);
        await context.Database.MigrateAsync();
        ServiceCollection services = new();
        services.AddRabbitMqOutboxPublisher(new ConfigurationBuilder().AddInMemoryCollection(Settings()).Build());
        _publisher = services.BuildServiceProvider();
    }

    public Dictionary<string, string?> Settings()
    {
        return new Dictionary<string, string?>
        {
            ["ConnectionStrings:MatchingDatabase"] = Database.GetConnectionString(),
            ["AiRuntime:BaseUrl"] = "",
            ["DraftAnalysis:TraitsModelVersion"] = "mock-labels-v1",
            ["Matching:UseTextFirstSuggestions"] = "false",
            ["ListingsPhotos:ApiKey"] = "test-only-photo-key",
            ["ListingSnapshots:ConsumerEnabled"] = "true",
            ["ListingSnapshots:IdleDelay"] = "00:00:00.100",
            ["ListingSnapshots:RetryDelay"] = "00:00:00.200",
            ["RabbitMq:HostName"] = Rabbit.Hostname,
            ["RabbitMq:Port"] = Rabbit.GetMappedPublicPort(5672).ToString(CultureInfo.InvariantCulture),
            ["RabbitMq:UserName"] = RabbitUser,
            ["RabbitMq:Password"] = RabbitPassword,
            ["RabbitMq:Exchange"] = Exchange,
            ["RabbitMq:ConnectionTimeout"] = "00:00:05",
            ["RabbitMq:Bindings:" + ListingSearchSnapshot.Queue + ":0"] = ListingSearchSnapshot.RoutingKey
        };
    }

    public async Task DisposeAsync()
    {
        if (_publisher is not null)
        {
            await _publisher.DisposeAsync();
        }

        await Rabbit.DisposeAsync();
        await Database.DisposeAsync();
    }
}
