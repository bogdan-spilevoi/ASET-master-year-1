using SmartLost.BuildingBlocks.Core.Entities;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.BuildingBlocks.Core.Validation;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Domain.Errors;
using SmartLost.MatchingService.Domain.ValueObjects;

namespace SmartLost.MatchingService.Domain.Entities;

/// <summary>
/// Matching-owned search projection derived from a confirmed Listings snapshot.
/// The identifier is the source listing ID; it is a logical reference, not a foreign key.
/// </summary>
public sealed class SearchListing : AggregateRoot<Guid>
{
    public const int MaximumLocationLength = 200;
    public const int MaximumKeyLength = 100;
    public const int MaximumColourLength = 50;

    private SearchListing()
    {
    }

    public int SourceRevision
    {
        get; private set;
    }

    public long ChangeSequence
    {
        get; private set;
    }

    public ListingType Type
    {
        get; private set;
    }

    public Guid AuthorId
    {
        get; private set;
    }

    /// <summary>Current photo identifier, or null when the source listing has no photo.</summary>
    public Guid? CurrentPhotoId
    {
        get; private set;
    }

    public int? CurrentPhotoRevision
    {
        get; private set;
    }

    /// <summary>Current photo pair, or null when the source listing has no photo.</summary>
    public PhotoReference? CurrentPhoto => CurrentPhotoId is Guid photoId && CurrentPhotoRevision is int revision
        ? new PhotoReference(photoId, revision)
        : null;

    public IReadOnlySet<string> CategoryKeys { get; private set; } = new HashSet<string>();

    public string? BroadClass
    {
        get; private set;
    }

    public string[] BroadClasses
    {
        get; private set;
    } = [];

    public IReadOnlySet<string> CanonicalCategoryKeys { get; private set; } = new HashSet<string>();

    public string? Colour
    {
        get; private set;
    }

    public IReadOnlySet<string> Traits { get; private set; } = new HashSet<string>();

    public DateOnly OccurredOn
    {
        get; private set;
    }

    public double? Latitude
    {
        get; private set;
    }

    public double? Longitude
    {
        get; private set;
    }

    public string Location { get; private set; } = string.Empty;

    /// <summary>Projected Open, unreserved, unconsumed and unrecovered state supplied by Listings.</summary>
    public bool Eligible
    {
        get; private set;
    }

    public static SearchListing Create(
        Guid listingId,
        int sourceRevision,
        long changeSequence,
        ListingType type,
        Guid authorId,
        PhotoReference? currentPhoto,
        IEnumerable<string> categoryKeys,
        string? colour,
        IEnumerable<string> traits,
        DateOnly occurredOn,
        string location,
        bool eligible,
        string? broadClass = null, double? latitude = null, double? longitude = null,
        IEnumerable<string>? broadClasses = null)
    {
        Guard.Against(listingId == Guid.Empty, MatchingErrors.ListingIdRequired);
        Guard.Against(sourceRevision < 1, MatchingErrors.InvalidSourceRevision);
        Guard.Against(changeSequence < 0, MatchingErrors.InvalidChangeSequence);
        Guard.Against(!Enum.IsDefined(type), MatchingErrors.InvalidListingType);
        Guard.Against(authorId == Guid.Empty, MatchingErrors.AuthorIdRequired);
        if (latitude.HasValue || longitude.HasValue)
        {
            Guard.Against(!GeoCoordinates.IsValid(latitude, longitude), MatchingErrors.InvalidCoordinates);
            Guard.Against(location?.Trim().Length > MaximumLocationLength, MatchingErrors.LocationRequired);
        }
        else
        {
            Guard.NotNullOrWhiteSpace(location, MatchingErrors.LocationRequired, MaximumLocationLength);
        }
        Guard.Against(colour is not null && (string.IsNullOrWhiteSpace(colour) || colour.Trim().Length > MaximumColourLength),
            MatchingErrors.InvalidColour);

        string? group = broadClass?.Trim().ToLowerInvariant();
        Guard.Against(group is { Length: 0 or > MaximumKeyLength }, MatchingErrors.InvalidCategoryKey);
        string[] classes = [.. NormalizeKeys(broadClasses ?? (group is null ? [] : [group]), MatchingErrors.InvalidCategoryKey)
            .Order(StringComparer.Ordinal)];
        return new SearchListing
        {
            Id = listingId,
            SourceRevision = sourceRevision,
            ChangeSequence = changeSequence,
            Type = type,
            AuthorId = authorId,
            CurrentPhotoId = currentPhoto?.PhotoId,
            CurrentPhotoRevision = currentPhoto?.Revision,
            BroadClass = group ?? classes.FirstOrDefault(),
            CategoryKeys = NormalizeKeys(categoryKeys, MatchingErrors.InvalidCategoryKey),
            BroadClasses = classes,
            Colour = colour?.Trim().ToLowerInvariant(),
            Traits = NormalizeKeys(traits, MatchingErrors.InvalidTrait),
            OccurredOn = occurredOn,
            Location = location?.Trim() ?? string.Empty,
            Latitude = latitude,
            Longitude = longitude,
            Eligible = eligible
        };
    }

    private static HashSet<string> NormalizeKeys(IEnumerable<string> values, Error error)
    {
        Guard.NotNull(values, error);
        HashSet<string> normalized = new(StringComparer.Ordinal);
        foreach (string value in values)
        {
            Guard.NotNullOrWhiteSpace(value, error);
            string key = value.Trim().ToLowerInvariant();
            Guard.Against(key.Length > MaximumKeyLength, error);
            normalized.Add(key);
        }

        return normalized;
    }
}
