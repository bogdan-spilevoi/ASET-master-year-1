using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Domain.Entities;

namespace SmartLost.MatchingService.Application.Interfaces;

public interface ISearchListingRepository
{
    Task<SearchListing?> GetAsync(Guid listingId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns a coarse candidate pool for the source, such as eligible opposite-type projections.
    /// The domain CandidatePolicy reapplies every eligibility rule to the returned pool.
    /// </summary>
    Task<IReadOnlyList<SearchListing>> GetCandidatePoolAsync(SearchListing source, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically inserts the projection, or replaces it only when the stored change sequence is older.
    /// Returns false when the stored sequence is equal or newer.
    /// </summary>
    Task<bool> UpsertIfNewerAsync(SearchListing listing, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically records a newer sequence as ineligible without trusting its descriptive values; an absent
    /// projection is created as an ineligible placeholder. Returns false when the stored sequence is equal or newer.
    /// </summary>
    Task<bool> SuppressIfNewerAsync(Guid listingId, ListingType type, Guid authorId, int sourceRevision, long changeSequence,
        DateOnly occurredOn, CancellationToken cancellationToken);
}
