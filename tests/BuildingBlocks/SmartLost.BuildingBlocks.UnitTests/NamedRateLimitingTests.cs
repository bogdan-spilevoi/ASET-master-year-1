using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmartLost.BuildingBlocks.Application.RateLimiting;
using SmartLost.BuildingBlocks.Infrastructure.RateLimiting;
using Xunit;

namespace SmartLost.BuildingBlocks.UnitTests;

public sealed class NamedRateLimitingTests
{
    [Fact]
    public async Task NamedBudgetsAndSubjectsAreIndependentAndRefillOneTokenAtATime()
    {
        var clock = new BucketClock();
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RateLimiting:Policies:feed:Capacity"] = "2",
            ["RateLimiting:Policies:feed:RefillInterval"] = "00:00:02",
            ["RateLimiting:Policies:export:Capacity"] = "1"
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddBuildingBlocksRateLimiting(configuration, "test")
            .AddTokenBucketPolicy(configuration, "feed")
            .AddTokenBucketPolicy(configuration, "export");
        await using ServiceProvider provider = services.BuildServiceProvider();
        IRateLimiter limiter = provider.GetRequiredService<IRateLimiter>();
        var owner = Guid.NewGuid();

        await AssertDecisionAsync("feed", owner, RateLimitOutcome.Allowed);
        await AssertDecisionAsync("feed", owner, RateLimitOutcome.Allowed);
        await AssertDecisionAsync("feed", owner, RateLimitOutcome.Limited, 2);
        await AssertDecisionAsync("export", owner, RateLimitOutcome.Allowed);
        await AssertDecisionAsync("export", owner, RateLimitOutcome.Limited, 2);
        await AssertDecisionAsync("feed", Guid.NewGuid(), RateLimitOutcome.Allowed);

        clock.Advance(TimeSpan.FromSeconds(1));
        await AssertDecisionAsync("feed", owner, RateLimitOutcome.Limited, 1);
        clock.Advance(TimeSpan.FromSeconds(1));
        await AssertDecisionAsync("feed", owner, RateLimitOutcome.Allowed);
        await AssertDecisionAsync("feed", owner, RateLimitOutcome.Limited, 2);

        clock.Advance(TimeSpan.FromSeconds(20));
        await AssertDecisionAsync("feed", owner, RateLimitOutcome.Allowed);
        await AssertDecisionAsync("feed", owner, RateLimitOutcome.Allowed);
        await AssertDecisionAsync("feed", owner, RateLimitOutcome.Limited, 2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => limiter.AcquireAsync("unknown", owner, CancellationToken.None).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => limiter.AcquireAsync("feed", Guid.Empty, CancellationToken.None).AsTask());

        async Task AssertDecisionAsync(string policy, Guid subject, RateLimitOutcome outcome, int retrySeconds = 0)
        {
            Assert.Equal(new RateLimitDecision(outcome, TimeSpan.FromSeconds(retrySeconds)),
                await limiter.AcquireAsync(policy, subject, CancellationToken.None));
        }
    }

    [Fact]
    public async Task InvalidNamedPolicyIsRejected()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RateLimiting:Policies:feed:Capacity"] = "0"
        }).Build();
        var services = new ServiceCollection();
        services.AddTokenBucketPolicy(configuration, "feed");
        await using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptionsMonitor<TokenBucketPolicy>>().Get("feed"));
    }

    private sealed class BucketClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            return _ticks;
        }

        public void Advance(TimeSpan duration)
        {
            _ticks += duration.Ticks;
        }
    }
}
