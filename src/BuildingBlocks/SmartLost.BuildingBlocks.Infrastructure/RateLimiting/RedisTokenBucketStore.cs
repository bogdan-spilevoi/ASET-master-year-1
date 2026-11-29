using Microsoft.Extensions.Logging;
using SmartLost.BuildingBlocks.Application.RateLimiting;
using SmartLost.BuildingBlocks.Infrastructure.Caching;
using StackExchange.Redis;

namespace SmartLost.BuildingBlocks.Infrastructure.RateLimiting;

internal sealed class RedisTokenBucketStore(string connectionString, ILogger<RedisTokenBucketStore> logger) : ITokenBucketStore, IDisposable, IAsyncDisposable
{
    private const string Acquire = """
        local capacity = tonumber(ARGV[1])
        local interval = tonumber(ARGV[2])
        local time = redis.call('TIME')
        local now = tonumber(time[1]) * 1000 + math.floor(tonumber(time[2]) / 1000)
        local state = redis.call('HMGET', KEYS[1], 'tokens', 'refilledAt')
        local tokens = tonumber(state[1]) or capacity
        local refilledAt = tonumber(state[2]) or now
        local periods = math.floor(math.max(now - refilledAt, 0) / interval)
        tokens = math.min(capacity, tokens + periods)
        if tokens == capacity then
            refilledAt = now
        else
            refilledAt = refilledAt + periods * interval
        end
        if tokens == 0 then
            return {0, refilledAt + interval - now}
        end
        redis.call('HSET', KEYS[1], 'tokens', tokens - 1, 'refilledAt', refilledAt)
        redis.call('PEXPIRE', KEYS[1], capacity * interval)
        return {1, 0}
        """;

    private static readonly Action<ILogger, Exception?> _unavailable = LoggerMessage.Define(LogLevel.Warning,
        new EventId(1410, "RateLimitStoreUnavailable"), "The distributed rate limiter is unavailable.");

    private Lazy<Task<ConnectionMultiplexer>> _connection = CreateConnection(connectionString);

    public async ValueTask<RateLimitDecision> AcquireAsync(string key, TokenBucketPolicy policy, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Lazy<Task<ConnectionMultiplexer>> connection = Volatile.Read(ref _connection);
        try
        {
            ConnectionMultiplexer redis = await connection.Value.WaitAsync(cancellationToken);
            RedisResult result = await redis.GetDatabase().ScriptEvaluateAsync(Acquire, [key],
                [policy.Capacity, policy.RefillInterval.Ticks / TimeSpan.TicksPerMillisecond]).WaitAsync(cancellationToken);
            var values = (RedisResult[])result!;
            RateLimitOutcome outcome = (int)values[0] == 1 ? RateLimitOutcome.Allowed : RateLimitOutcome.Limited;
            return new RateLimitDecision(outcome, TimeSpan.FromMilliseconds((long)values[1]));
        }
        catch (RedisException error) when (!cancellationToken.IsCancellationRequested)
        {
            if (connection.Value.IsFaulted)
            {
                Interlocked.CompareExchange(ref _connection, CreateConnection(connectionString), connection);
            }

            _unavailable(logger, error);
            return new RateLimitDecision(RateLimitOutcome.Unavailable, policy.RefillInterval);
        }
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        Lazy<Task<ConnectionMultiplexer>> connection = _connection;
        if (!connection.IsValueCreated)
        {
            return;
        }

        try
        {
            ConnectionMultiplexer redis = await connection.Value;
            await redis.DisposeAsync();
        }
        catch (RedisException)
        {
            // The connection never became usable.
        }
    }

    private static Lazy<Task<ConnectionMultiplexer>> CreateConnection(string connectionString)
    {
        return new Lazy<Task<ConnectionMultiplexer>>(() => ConnectionMultiplexer.ConnectAsync(RedisQueryCacheStore.CreateOptions(connectionString)));
    }
}
