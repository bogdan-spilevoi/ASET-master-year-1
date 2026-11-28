using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Queries.GetSuggestionThumbnail;

public sealed class GetSuggestionThumbnailQueryHandler(ICurrentUser user, ISuggestionStore store)
    : IRequestHandler<GetSuggestionThumbnailQuery, Result<PrivatePhotoDto>>
{
    public async Task<Result<PrivatePhotoDto>> Handle(GetSuggestionThumbnailQuery request, CancellationToken cancellationToken)
    {
        PrivatePhotoDto? photo = await store.ReadThumbnailSourceAsync(user.GetRequiredUserId(), request.ListingId,
            request.CandidateId, request.PhotoId, request.PhotoRevision, cancellationToken);
        return photo is null ? Result<PrivatePhotoDto>.Failure(ListingErrors.NotFound) : Result<PrivatePhotoDto>.Success(photo);
    }
}
