namespace SmartLost.BuildingBlocks.Application.RateLimiting;

public interface IRateLimiter
{
    ValueTask<RateLimitDecision> AcquireAsync(string policy, Guid subject, CancellationToken cancellationToken);
}
