using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Domain.Entities;

namespace SmartLost.ListingsService.Application.Interfaces;

public interface IDraftPhotoStore
{
    Task<bool> IsOwnedFocusPhotoAsync(Guid owner, DraftPhotoTarget photo, CancellationToken token);

    void Add(Listing draft, byte[] bytes);
    Task<PhotoContentDto?> ReadOwnedDraftPhotoAsync(Guid listingId, Guid authorId, CancellationToken cancellationToken);
    Task<PhotoContentDto?> ReadAsync(Guid listingId, Guid photoId, int revision, CancellationToken cancellationToken);
}
