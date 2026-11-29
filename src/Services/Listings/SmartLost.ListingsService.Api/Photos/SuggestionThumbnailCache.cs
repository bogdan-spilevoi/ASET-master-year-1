using Microsoft.Extensions.Caching.Memory;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;

namespace SmartLost.ListingsService.Api.Photos;

public sealed class SuggestionThumbnailCache : ISuggestionThumbnailCache, IDisposable
{
    private const int RenderingVersion = 1;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 32 * 1024 * 1024 });
    private readonly SemaphoreSlim[] _stripes = [.. Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1))];

    public async Task<PrivatePhotoDto?> GetOrCreateAsync(Guid photoId, int revision,
        Func<CancellationToken, Task<PrivatePhotoDto?>> readOriginal, CancellationToken token)
    {
        (Guid, int, int) key = (photoId, revision, RenderingVersion);
        if (_cache.TryGetValue(key, out PrivatePhotoDto? cached))
        {
            return cached;
        }

        // Bounded striped locks collapse concurrent cold reads without retaining one lock per photo.
        SemaphoreSlim stripe = _stripes[(uint)key.GetHashCode() % (uint)_stripes.Length];
        await stripe.WaitAsync(token);
        try
        {
            if (_cache.TryGetValue(key, out cached))
            {
                return cached;
            }

            PrivatePhotoDto? original = await readOriginal(token);
            byte[]? png = original is null ? null : SuggestionThumbnail.Render(original.Bytes);
            if (png is null)
            {
                return null;
            }

            var thumbnail = new PrivatePhotoDto("image/png", png);
            _cache.Set(key, thumbnail, new MemoryCacheEntryOptions
            {
                Size = png.Length,
                SlidingExpiration = TimeSpan.FromMinutes(30)
            });
            return thumbnail;
        }
        finally
        {
            stripe.Release();
        }
    }

    public void Dispose()
    {
        _cache.Dispose();
        foreach (SemaphoreSlim stripe in _stripes)
        {
            stripe.Dispose();
        }
    }
}
