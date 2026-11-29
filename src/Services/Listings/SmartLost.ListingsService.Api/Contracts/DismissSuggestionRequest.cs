namespace SmartLost.ListingsService.Api.Contracts;

public sealed record DismissSuggestionRequest(Guid SourcePhotoId, int SourcePhotoRevision, Guid CandidatePhotoId, int CandidatePhotoRevision);
