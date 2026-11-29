namespace SmartLost.BuildingBlocks.Infrastructure.RateLimiting;

public sealed class TokenBucketPolicy
{
    public int Capacity { get; set; } = 5;

    public TimeSpan RefillInterval { get; set; } = TimeSpan.FromSeconds(2);

    internal bool IsValid()
    {
        return Capacity > 0 && RefillInterval.Ticks >= TimeSpan.TicksPerMillisecond &&
            RefillInterval.Ticks % TimeSpan.TicksPerMillisecond == 0 &&
            RefillInterval.Ticks <= TimeSpan.FromDays(30).Ticks / Capacity;
    }
}
