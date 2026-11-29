namespace SmartLost.MatchingService.Application.Contracts;

public sealed record VisualSearchPage(int? SourceRevision, bool Eligible, Guid? SourcePhotoId, int? SourcePhotoRevision,
    Guid? SourceEmbeddingId, IReadOnlyList<VisualSearchHit> Hits, bool PreparationFailed = false, Guid? CategoryStamp = null);
