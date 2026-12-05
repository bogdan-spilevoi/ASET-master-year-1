using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SmartLost.MatchingService.Infrastructure.AutomaticSuggestions;

public sealed class AutomaticSuggestionWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<AutomaticSuggestionWorker> logger) : BackgroundService
{
    private static readonly Action<ILogger, Exception?> _retry = LoggerMessage.Define(LogLevel.Warning,
        new EventId(1534, "AutomaticSuggestionWorkerRetry"), "Automatic suggestion work will retry after a storage error.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<AutomaticSuggestionWork>().ProcessNextAsync(stoppingToken))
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
