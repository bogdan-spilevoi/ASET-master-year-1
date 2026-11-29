using MediatR;
using SmartLost.BuildingBlocks.Application.Authorization;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Application.Queries.GetSuggestionThumbnail;

[Authorize]
public sealed record GetSuggestionThumbnailQuery(Guid ListingId, Guid CandidateId, Guid PhotoId, int PhotoRevision)
    : IRequest<Result<PrivatePhotoDto>>;
