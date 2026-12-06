using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace SmartLost.ListingsService.Application.Monitoring;

public sealed class PublicationMonitor(ILogger<PublicationMonitor> logger, TimeProvider clock)
{
    private static readonly Meter _meter = new("SmartLost.Listings.Publication");
    private static readonly Counter<long> _checks = _meter.CreateCounter<long>("smartlost.publication.checks");
    private static readonly Gauge<long> _lastViolation = _meter.CreateGauge<long>("smartlost.publication.violation.last_seen", "s");

    private static readonly Action<ILogger, Guid, int, int, Exception?> _logViolation =
        LoggerMessage.Define<Guid, int, int>(LogLevel.Error, new EventId(2230, "LogViolation"),
            "Publication rule violated for {ListingId}. Revision {SubmittedRevision} committed against draft revision {LoadedRevision}.");

    public void Observe(Guid listingId, int submittedRevision, int loadedRevision, bool committed, bool rejectedForRevision)
    {
        bool isCurrent = submittedRevision == loadedRevision;
        if (committed && !isCurrent)
        {
            _checks.Add(1, new KeyValuePair<string, object?>("verdict", "violation"));
            _lastViolation.Record(clock.GetUtcNow().ToUnixTimeSeconds());
            _logViolation(logger, listingId, submittedRevision, loadedRevision, null);
        }
        else if (committed || (!isCurrent && rejectedForRevision))
        {
            _checks.Add(1, new KeyValuePair<string, object?>("verdict", "validated"));
        }
    }
}
