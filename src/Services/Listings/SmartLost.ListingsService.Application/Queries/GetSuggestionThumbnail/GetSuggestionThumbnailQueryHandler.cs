using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Queries.GetSuggestionThumbnail;

public sealed class GetSuggestionThumbnailQueryHandler(ICurrentUser user, ISuggestionStore store,
    IDraftPhotoStore photos, ISuggestionThumbnailCache cache)
    : IRequestHandler<GetSuggestionThumbnailQuery, Result<PrivatePhotoDto>>
{
    public async Task<Result<PrivatePhotoDto>> Handle(GetSuggestionThumbnailQuery request, CancellationToken cancellationToken)
    {
        if (!await store.CanReadThumbnailAsync(user.GetRequiredUserId(), request.ListingId,
                request.CandidateId, request.PhotoId, request.PhotoRevision, cancellationToken))
        {
            return Result<PrivatePhotoDto>.Failure(ListingErrors.NotFound);
        }

        PrivatePhotoDto? photo = await cache.GetOrCreateAsync(request.PhotoId, request.PhotoRevision,
            token => photos.ReadAsync(request.CandidateId, request.PhotoId, request.PhotoRevision, token), cancellationToken);
        return photo is null ? Result<PrivatePhotoDto>.Failure(ListingErrors.NotFound) : Result<PrivatePhotoDto>.Success(photo);
    }
}
