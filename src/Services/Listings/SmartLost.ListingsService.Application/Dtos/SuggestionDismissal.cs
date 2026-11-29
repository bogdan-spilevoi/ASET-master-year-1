namespace SmartLost.ListingsService.Application.Dtos;

public sealed record SuggestionDismissal(Guid OwnerId, Guid SourceListingId, Guid CandidateListingId,
    Guid SourcePhotoId, int SourcePhotoRevision, Guid CandidatePhotoId, int CandidatePhotoRevision);
