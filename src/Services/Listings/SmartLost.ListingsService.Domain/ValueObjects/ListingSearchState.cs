using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Domain.Enums;

namespace SmartLost.ListingsService.Domain.ValueObjects;

/// <summary>The searchable state of a listing at one change sequence; category keys are normalized names.</summary>
public sealed record ListingSearchState(
    Guid ListingId,
    Guid AuthorId,
    ListingType Type,
    ListingState State,
    int Revision,
    long ChangeSequence,
    DateOnly OccurredOn,
    string Location,
    string? Colour,
    IReadOnlyList<string> Traits,
    IReadOnlyList<string> CategoryKeys,
    Guid? PhotoId,
    int? PhotoRevision,
    bool Eligible,
    IReadOnlyList<string>? BroadClasses = null, double? Latitude = null, double? Longitude = null);
