using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class SearchBenchmarkAttribute : FactAttribute
{
    public SearchBenchmarkAttribute()
    {
        if (Environment.GetEnvironmentVariable("SMARTLOST_SEARCH_BENCHMARK") != "1")
        {
            Skip = "Set SMARTLOST_SEARCH_BENCHMARK=1 to measure exact search on a local Docker engine.";
        }
    }
}
