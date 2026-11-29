using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Application.Interfaces;

public interface ISuggestionThumbnailCache
{
    Task<PrivatePhotoDto?> GetOrCreateAsync(Guid photoId, int revision, Func<CancellationToken, Task<PrivatePhotoDto?>> readOriginal,
        CancellationToken token);
}
