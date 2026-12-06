using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace SmartLost.ListingsService.Application.Monitoring;

public sealed partial class PublicationMonitor(ILogger<PublicationMonitor> logger, TimeProvider clock)
{
    private static readonly Meter _meter = new("SmartLost.Listings.Publication");
    private static readonly Counter<long> _checks = _meter.CreateCounter<long>("smartlost.publication.checks");
    private static readonly Gauge<long> _lastViolation = _meter.CreateGauge<long>("smartlost.publication.violation.last_seen", "s");

    public void Observe(Guid listingId, int submittedRevision, int loadedRevision, bool committed, bool rejectedForRevision)
    {
        bool isCurrent = submittedRevision == loadedRevision;
        if (committed && !isCurrent)
        {
            _checks.Add(1, new KeyValuePair<string, object?>("verdict", "violation"));
            _lastViolation.Record(clock.GetUtcNow().ToUnixTimeSeconds());
            LogViolation(listingId, submittedRevision, loadedRevision);
        }
        else if (committed || (!isCurrent && rejectedForRevision))
        {
            _checks.Add(1, new KeyValuePair<string, object?>("verdict", "validated"));
        }
    }

    [LoggerMessage(EventId = 2230, Level = LogLevel.Error,
        Message = "Publication rule violated for {ListingId}. Revision {SubmittedRevision} committed against draft revision {LoadedRevision}.")]
    private partial void LogViolation(Guid listingId, int submittedRevision, int loadedRevision);
}
