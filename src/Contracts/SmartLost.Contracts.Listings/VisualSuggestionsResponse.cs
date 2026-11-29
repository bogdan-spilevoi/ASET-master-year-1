namespace SmartLost.Contracts.Listings;

public sealed record VisualSuggestionsResponse(VisualSuggestionStatus Status, Guid ListingId, int? SourceRevision,
    Guid? SourcePhotoId, int? SourcePhotoRevision, IReadOnlyList<VisualSuggestion> Suggestions, string? NextCursor);
