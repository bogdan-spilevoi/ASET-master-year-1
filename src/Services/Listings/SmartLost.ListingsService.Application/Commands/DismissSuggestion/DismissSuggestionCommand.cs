using MediatR;
using SmartLost.BuildingBlocks.Application.Authorization;
using SmartLost.BuildingBlocks.Core.Results;

namespace SmartLost.ListingsService.Application.Commands.DismissSuggestion;

[Authorize]
public sealed record DismissSuggestionCommand(Guid ListingId, Guid CandidateId, Guid SourcePhotoId,
    int SourcePhotoRevision, Guid CandidatePhotoId, int CandidatePhotoRevision) : IRequest<Result>;
