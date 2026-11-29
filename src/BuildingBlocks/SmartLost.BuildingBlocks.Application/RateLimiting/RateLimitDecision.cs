namespace SmartLost.BuildingBlocks.Application.RateLimiting;

public readonly record struct RateLimitDecision(RateLimitOutcome Outcome, TimeSpan RetryAfter);
