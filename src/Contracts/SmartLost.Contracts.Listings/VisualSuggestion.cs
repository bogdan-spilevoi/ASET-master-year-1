namespace SmartLost.Contracts.Listings;

public sealed record VisualSuggestion(Guid ListingId, int ListingRevision, Guid PhotoId, int PhotoRevision, double Similarity,
    string? Cursor = null, double? MatchScore = null);
