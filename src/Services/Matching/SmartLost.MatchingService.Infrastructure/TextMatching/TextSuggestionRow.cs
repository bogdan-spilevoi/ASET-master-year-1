namespace SmartLost.MatchingService.Infrastructure.TextMatching;

public sealed record TextSuggestionRow(int? SourceRevision, bool? Eligible, Guid? CurrentPhotoId, int? CurrentPhotoRevision,
    Guid? EmbeddingId, string? Fingerprint, long? CorpusVersion, bool? ImageFailed, bool MoreText,
    Guid? ListingId, int? ListingRevision, Guid? PhotoId, int? PhotoRevision, double? VisualSimilarity, double? MatchScore);
