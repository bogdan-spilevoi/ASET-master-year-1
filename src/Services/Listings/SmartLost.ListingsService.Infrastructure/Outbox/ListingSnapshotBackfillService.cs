using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace SmartLost.ListingsService.Infrastructure.Outbox;

/// <summary>Finite worker mode: runs one backfill, then stops the host; a failure sets exit code 1.</summary>
public sealed class ListingSnapshotBackfillService(
    IServiceScopeFactory scopes,
    IOptions<ListingSnapshotBackfillOptions> options,
    IHostApplicationLifetime lifetime,
    ILogger<ListingSnapshotBackfillService> logger) : BackgroundService
{
    private static readonly Action<ILogger, int, int, Exception?> _completed = LoggerMessage.Define<int, int>(LogLevel.Information,
        new EventId(1130, "SnapshotBackfillCompleted"),
        "Listing snapshot backfill read {PublishedListings} published listings and staged {StagedMessages} new Outbox messages.");
    private static readonly Action<ILogger, Exception?> _failed = LoggerMessage.Define(LogLevel.Error,
        new EventId(1131, "SnapshotBackfillFailed"), "Listing snapshot backfill failed; rerun it after fixing the cause.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            ListingSnapshotBackfillResult result = await scope.ServiceProvider.GetRequiredService<ListingSnapshotBackfill>()
                .RunAsync(options.Value.BatchSize, stoppingToken);
            _completed(logger, result.PublishedListings, result.StagedMessages, null);
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested)
        {
            _failed(logger, error);
            Environment.ExitCode = 1;
        }
        finally
        {
            lifetime.StopApplication();
        }
    }
}
