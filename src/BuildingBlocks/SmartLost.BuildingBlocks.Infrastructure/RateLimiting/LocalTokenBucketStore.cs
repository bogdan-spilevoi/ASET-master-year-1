using Microsoft.Extensions.Caching.Memory;
using SmartLost.BuildingBlocks.Application.RateLimiting;

namespace SmartLost.BuildingBlocks.Infrastructure.RateLimiting;

internal sealed class LocalTokenBucketStore(TimeProvider clock) : ITokenBucketStore, IDisposable
{
    private readonly MemoryCache _buckets = new(new MemoryCacheOptions());
    private readonly Lock _gate = new();
    private readonly long _origin = clock.GetTimestamp();

    public ValueTask<RateLimitDecision> AcquireAsync(string key, TokenBucketPolicy policy, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            long now = clock.GetElapsedTime(_origin).Ticks;
            long interval = policy.RefillInterval.Ticks;
            Bucket state = _buckets.TryGetValue(key, out Bucket cached) ? cached : new Bucket(policy.Capacity, now);
            long periods = (now - state.RefilledAt) / interval;
            long tokens = Math.Min(policy.Capacity, state.Tokens + periods);
            long refilledAt = tokens == policy.Capacity ? now : state.RefilledAt + (periods * interval);

            if (tokens == 0)
            {
                return ValueTask.FromResult(new RateLimitDecision(RateLimitOutcome.Limited,
                    TimeSpan.FromTicks(refilledAt + interval - now)));
            }

            _buckets.Set(key, new Bucket((int)tokens - 1, refilledAt), TimeSpan.FromTicks(policy.Capacity * interval));
            return ValueTask.FromResult(new RateLimitDecision(RateLimitOutcome.Allowed, TimeSpan.Zero));
        }
    }

    public void Dispose()
    {
        _buckets.Dispose();
    }

    private readonly record struct Bucket(int Tokens, long RefilledAt);
}
