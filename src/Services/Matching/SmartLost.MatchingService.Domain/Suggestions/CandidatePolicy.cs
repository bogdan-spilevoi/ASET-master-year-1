using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Domain.Entities;

namespace SmartLost.MatchingService.Domain.Suggestions;

/// <summary>Eligibility rules for a source/candidate pair, applied to the Matching projection.</summary>
public static class CandidatePolicy
{
    /// <summary>The baseline permits a Found date at most this many days before the Lost date.</summary>
    public const int DefaultFoundBeforeLostToleranceDays = VisualSuggestionLimits.FoundBeforeLostToleranceDays;

    public static bool IsCandidate(SearchListing source, SearchListing candidate,
        int foundBeforeLostToleranceDays = DefaultFoundBeforeLostToleranceDays)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentOutOfRangeException.ThrowIfNegative(foundBeforeLostToleranceDays);

        if (candidate.Id == source.Id || !candidate.Eligible || candidate.Type == source.Type ||
            candidate.AuthorId == source.AuthorId || (!candidate.CategoryKeys.Overlaps(source.CategoryKeys) &&
            !BroadClasses(source).Intersect(BroadClasses(candidate), StringComparer.Ordinal).Any()))
        {
            return false;
        }

        (SearchListing lost, SearchListing found) = source.Type == ListingType.Lost ? (source, candidate) : (candidate, source);
        return lost.OccurredOn.DayNumber - found.OccurredOn.DayNumber <= foundBeforeLostToleranceDays;
    }

    private static string[] BroadClasses(SearchListing listing)
    {
        return listing.BroadClasses.Length == 0 && listing.BroadClass is string legacy ? [legacy] : listing.BroadClasses;
    }

    public static IReadOnlyList<SearchListing> Select(SearchListing source, IEnumerable<SearchListing> pool,
        int foundBeforeLostToleranceDays = DefaultFoundBeforeLostToleranceDays)
    {
        ArgumentNullException.ThrowIfNull(pool);
        SearchListing[] eligible = [.. pool.Where(candidate => IsCandidate(source, candidate, foundBeforeLostToleranceDays))];
        SearchListing[] exact = [.. eligible.Where(candidate => candidate.CategoryKeys.Overlaps(source.CategoryKeys))];
        return exact.Length > 0 ? exact : eligible;
    }
}
