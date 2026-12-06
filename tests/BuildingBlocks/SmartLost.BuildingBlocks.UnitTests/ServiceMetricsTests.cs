using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using SmartLost.BuildingBlocks.AspNetCore.Diagnostics;
using SmartLost.BuildingBlocks.Infrastructure.Diagnostics;
using Xunit;

namespace SmartLost.BuildingBlocks.UnitTests;

public sealed class ServiceMetricsTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("http://localhost:9090/api/v1/otlp/v1/metrics", true)]
    public void MetricsExporterIsOptIn(string? endpoint, bool enabled)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Monitoring:MetricsEndpoint"] = endpoint
            }).Build();
        using ServiceProvider provider = new ServiceCollection()
            .AddSmartLostMetrics(configuration, "metrics-test").BuildServiceProvider();
        Assert.Equal(enabled, provider.GetService<MeterProvider>() is not null);
    }

    [Fact]
    public async Task DatabaseCommandsReportBoundedLabelsForReadsWritesAndOther()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        DbContextOptions options = new DbContextOptionsBuilder().UseSqlite(connection)
            .AddInterceptors(DatabaseCommandMetrics.Instance).Options;
        await using var db = new DbContext(options);
        var operations = new ConcurrentQueue<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Name == "smartlost.database.command.duration")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) => operations.Enqueue((string)tags[0].Value!));
        listener.Start();

        db.Database.ExecuteSqlRaw("CREATE TABLE metric_test (id integer primary key)");
        await db.Database.ExecuteSqlRawAsync("INSERT INTO metric_test VALUES (1)");
        Assert.Equal(1, db.Database.SqlQuery<int>($"""SELECT id AS "Value" FROM metric_test""").Single());
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""SELECT id AS "Value" FROM metric_test""").SingleAsync());
        await db.Database.ExecuteSqlRawAsync("/* smartlost:write */ WITH row AS (SELECT 2) INSERT INTO metric_test SELECT * FROM row");

        Assert.Equal(["other", "write", "read", "read", "write"], operations);
    }
}
