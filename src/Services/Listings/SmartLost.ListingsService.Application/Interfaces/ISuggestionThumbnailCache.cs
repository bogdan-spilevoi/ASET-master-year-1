using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Application.Interfaces;

public interface ISuggestionThumbnailCache
{
    Task<PhotoContentDto?> GetOrCreateAsync(Guid photoId, int revision, Func<CancellationToken, Task<PhotoContentDto?>> readOriginal,
        CancellationToken token);
}
