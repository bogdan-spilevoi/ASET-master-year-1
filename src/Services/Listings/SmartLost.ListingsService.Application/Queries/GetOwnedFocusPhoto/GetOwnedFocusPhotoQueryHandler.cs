using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Queries.GetOwnedFocusPhoto;

public sealed class GetOwnedFocusPhotoQueryHandler(ICurrentUser user, IDraftPhotoStore store)
    : IRequestHandler<GetOwnedFocusPhotoQuery, Result<DraftPhotoTarget>>
{
    public async Task<Result<DraftPhotoTarget>> Handle(GetOwnedFocusPhotoQuery request, CancellationToken cancellationToken)
    {
        return await store.IsOwnedFocusPhotoAsync(user.GetRequiredUserId(), request.Photo, cancellationToken)
            ? Result<DraftPhotoTarget>.Success(request.Photo)
            : Result<DraftPhotoTarget>.Failure(ListingErrors.NotFound);
    }
}
