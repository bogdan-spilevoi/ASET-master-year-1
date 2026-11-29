using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SmartLost.MatchingService.Infrastructure.Focus;

public sealed class PhotoFocusWorker(IServiceScopeFactory scopes, ILogger<PhotoFocusWorker> logger) : BackgroundService
{
    private static readonly Action<ILogger, Exception?> _failed = LoggerMessage.Define(LogLevel.Warning,
        new EventId(1533, "PhotoFocusWorkerRetry"), "Photo focus worker will retry.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<PhotoFocusProcessor>().ProcessNextAsync(stoppingToken))
                {
                    continue;
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                // A competing replica claimed the same job.
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                _failed(logger, error);
            }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }
}
