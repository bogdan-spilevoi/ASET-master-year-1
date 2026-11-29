using System.Security.Cryptography;
using System.Text;

namespace SmartLost.Contracts.Listings;

/// <summary>
/// Version-1 Outbox payload with the complete searchable state of one published listing at
/// <see cref="ChangeSequence"/>. Consumers apply only a strictly newer sequence, so duplicates and
/// older snapshots never overwrite newer state. Drafts are never sent.
/// </summary>
public sealed record ListingSearchSnapshot(
    Guid ListingId,
    Guid OwnerId,
    ListingType Type,
    DateOnly OccurredOn,
    int SourceRevision,
    long ChangeSequence,
    Guid? CurrentPhotoId,
    int? CurrentPhotoRevision,
    bool Eligible,
    IReadOnlyList<string> CategoryKeys,
    string? Colour,
    IReadOnlyList<string> Traits,
    string Location,
    IReadOnlyList<string>? BroadClasses = null, double? Latitude = null, double? Longitude = null)
{
    public const string RoutingKey = "listings.listing.search-snapshot";
    public const int Version = 1;
    public const string Queue = "smartlost.matching.listing-snapshots";

    /// <summary>Stable backfill message ID, so rerunning the backfill for an unchanged listing adds no message.</summary>
    public static Guid BackfillMessageId(Guid listingId, long changeSequence)
    {
        string target = FormattableString.Invariant($"listing-search-snapshot/v{Version}/backfill/{listingId:D}/{changeSequence}");
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(target)).AsSpan(0, 16));
    }
}
