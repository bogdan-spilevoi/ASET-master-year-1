namespace SmartLost.MatchingService.Application.Contracts;

public enum ListingSnapshotOutcome
{
    /// <summary>The snapshot was newer and replaced or created the projection.</summary>
    Applied = 0,

    /// <summary>The projection already had this or a newer change sequence; nothing changed.</summary>
    Stale = 1,

    /// <summary>
    /// The snapshot was newer but its values break Matching's projection rules. The projection advanced to its
    /// sequence as ineligible, so an older snapshot cannot make the listing searchable.
    /// </summary>
    Suppressed = 2,
}
