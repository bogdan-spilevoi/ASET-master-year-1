using System.Diagnostics.Metrics;

namespace SmartLost.MatchingService.Application.Profiling;

internal static class MatchingMetrics
{
    private static readonly Meter _meter = new("SmartLost.Matching");

    internal static readonly Histogram<double> AiDuration = _meter.CreateHistogram<double>("smartlost.ai.call.duration", "s");
    private static readonly Histogram<double> _publicationToSearchable = _meter.CreateHistogram<double>(
        "smartlost.publication.searchable.duration", "s");

    internal static void RecordPublicationSearchable(DateTime startedAtUtc, DateTime searchableAtUtc)
    {
        double seconds = (searchableAtUtc - startedAtUtc).TotalSeconds;
        if (seconds >= 0)
        {
            _publicationToSearchable.Record(seconds);
        }
    }
}
