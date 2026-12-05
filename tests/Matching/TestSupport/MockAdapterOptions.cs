namespace SmartLost.MatchingService.Tests.Support;

public sealed class MockAdapterOptions
{
    /// <summary>Delay applied to <c>slow:</c> appearances.</summary>
    public TimeSpan SlowDelay { get; set; } = TimeSpan.FromSeconds(3);
}
