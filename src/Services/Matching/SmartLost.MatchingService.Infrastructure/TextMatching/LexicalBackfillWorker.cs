using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SmartLost.MatchingService.Infrastructure.TextMatching;

public sealed class LexicalBackfillWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<LexicalBackfillWorker> logger) : BackgroundService
{
    private static readonly Action<ILogger, Exception?> _retry = LoggerMessage.Define(LogLevel.Warning,
        new EventId(1533, "LexicalBackfillWorkerRetry"), "Lexical backfill will retry after a storage error.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                LexicalBackfill processor = scope.ServiceProvider.GetRequiredService<LexicalBackfill>();
                int staged = await processor.BackfillBatchAsync(stoppingToken);
                if (staged > 0)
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
