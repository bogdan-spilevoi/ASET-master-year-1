using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SmartLost.MatchingService.Application.Commands.PrepareImageEmbedding;
using SmartLost.MatchingService.Domain.Enums;
using SmartLost.MatchingService.Infrastructure.Persistence;

namespace SmartLost.MatchingService.Infrastructure.Projection;

public sealed class PublishedEmbeddingWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<PublishedEmbeddingWorker> logger)
    : BackgroundService
{
    private static readonly Action<ILogger, Exception?> _retry = LoggerMessage.Define(
        LogLevel.Warning, new EventId(1532, "PublishedEmbeddingWorkerRetry"), "Published embedding worker will retry.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await ProcessNextAsync(stoppingToken))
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

    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        MatchingDbContext db = scope.ServiceProvider.GetRequiredService<MatchingDbContext>();
        DateTime now = clock.GetUtcNow().UtcDateTime;
        Guid? id = await db.EmbeddingPreparationTasks.AsNoTracking().Where(task => task.IsPublicationWork &&
                ((task.State == EmbeddingPreparationState.Pending && (task.NextAttemptAtUtc == null || task.NextAttemptAtUtc <= now)) ||
                 (task.State == EmbeddingPreparationState.Processing && task.LeaseExpiresAtUtc <= now)))
            .OrderBy(task => task.NextAttemptAtUtc ?? task.LeaseExpiresAtUtc).ThenBy(task => task.Id)
            .Select(task => (Guid?)task.Id).FirstOrDefaultAsync(cancellationToken);
        if (id is null)
        {
            return false;
        }

        await scope.ServiceProvider.GetRequiredService<ISender>().Send(new PrepareImageEmbeddingCommand(id.Value), cancellationToken);
        return true;
    }
}
