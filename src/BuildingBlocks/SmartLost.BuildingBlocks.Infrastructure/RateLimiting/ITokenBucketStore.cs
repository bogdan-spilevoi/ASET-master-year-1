using SmartLost.BuildingBlocks.Application.RateLimiting;

namespace SmartLost.BuildingBlocks.Infrastructure.RateLimiting;

internal interface ITokenBucketStore
{
    ValueTask<RateLimitDecision> AcquireAsync(string key, TokenBucketPolicy policy, CancellationToken cancellationToken);
}
