using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Application.Interfaces;

public interface ISuggestionStore
{
    Task<SuggestionSnapshot?> ReadAsync(Guid ownerId, Guid listingId, Guid[] candidateIds, CancellationToken token);

    Task DismissAsync(SuggestionDismissal dismissal, CancellationToken token);

    Task<PrivatePhotoDto?> ReadThumbnailSourceAsync(Guid ownerId, Guid listingId, Guid candidateId,
        Guid photoId, int photoRevision, CancellationToken token);
}
