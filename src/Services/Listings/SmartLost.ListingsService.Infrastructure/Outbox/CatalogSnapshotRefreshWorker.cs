using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SmartLost.ListingsService.Infrastructure.Outbox;

public sealed class CatalogSnapshotRefreshWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<CatalogSnapshotRefreshWorker> logger)
    : BackgroundService
{
    private static readonly Action<ILogger, Exception?> _retry = LoggerMessage.Define(LogLevel.Warning,
        new EventId(1540, "CatalogSnapshotRefreshRetry"), "Catalog snapshot refresh will retry.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                CatalogSnapshotRefresh refresh = scope.ServiceProvider.GetRequiredService<CatalogSnapshotRefresh>();
                if (await refresh.ProcessBatchAsync(100, stoppingToken))
                {
                    continue;
                }
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                _retry(logger, error);
            }
            await Task.Delay(TimeSpan.FromSeconds(2), clock, stoppingToken);
        }
    }
}
