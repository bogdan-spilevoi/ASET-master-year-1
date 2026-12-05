using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Queries.GetSuggestionThumbnail;

public sealed class GetSuggestionThumbnailQueryHandler(ICurrentUser user, ISuggestionStore store,
    IDraftPhotoStore photos, ISuggestionThumbnailCache cache)
    : IRequestHandler<GetSuggestionThumbnailQuery, Result<PhotoContentDto>>
{
    public async Task<Result<PhotoContentDto>> Handle(GetSuggestionThumbnailQuery request, CancellationToken cancellationToken)
    {
        if (!await store.CanReadThumbnailAsync(user.GetRequiredUserId(), request.ListingId,
                request.CandidateId, request.PhotoId, request.PhotoRevision, cancellationToken))
        {
            return Result<PhotoContentDto>.Failure(ListingErrors.NotFound);
        }

        PhotoContentDto? photo = await cache.GetOrCreateAsync(request.PhotoId, request.PhotoRevision,
            token => photos.ReadAsync(request.CandidateId, request.PhotoId, request.PhotoRevision, token), cancellationToken);
        return photo is null ? Result<PhotoContentDto>.Failure(ListingErrors.NotFound) : Result<PhotoContentDto>.Success(photo);
    }
}
