using Microsoft.AspNetCore.Mvc;
using SmartLost.BuildingBlocks.AspNetCore.Authentication;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Api.Photos;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;

namespace SmartLost.ListingsService.Api.Controllers;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("internal/listings/{listingId:guid}/photos/{photoId:guid}/revisions/{revision:int:min(1)}")]
public sealed class InternalPhotosController(IDraftPhotoStore store, IConfiguration configuration) : ControllerBase
{
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Get(Guid listingId, Guid photoId, int revision, CancellationToken cancellationToken)
    {
        if (HttpContext.Connection.LocalPort != 8082)
        {
            return NotFound();
        }
        string? key = configuration["ListingsPhotos:ApiKey"];
        if (!ServiceAccessKey.Matches(Request, "X-Listings-Photo-Key", key))
        {
            return Unauthorized();
        }
        PhotoContentDto? photo = await store.ReadAsync(listingId, photoId, revision, cancellationToken);
        return photo is null ? NotFound() : File(photo.Bytes, photo.MediaType);
    }

    [HttpGet("focus")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Focus(Guid listingId, Guid photoId, int revision, int? left, int? top, int? right, int? bottom,
        CancellationToken token)
    {
        if (HttpContext.Connection.LocalPort != 8082)
        {
            return NotFound();
        }
        if (!ServiceAccessKey.Matches(Request, "X-Listings-Photo-Key", configuration["ListingsPhotos:ApiKey"]))
        {
            return Unauthorized();
        }

        FocusBox? box = null;
        if (left.HasValue || top.HasValue || right.HasValue || bottom.HasValue)
        {
            if (left is not int x1 || top is not int y1 || right is not int x2 || bottom is not int y2)
            {
                return BadRequest();
            }
            box = new FocusBox(x1, y1, x2, y2);
            if (!box.IsValid())
            {
                return BadRequest();
            }
        }
        PhotoContentDto? photo = await store.ReadAsync(listingId, photoId, revision, token);
        byte[]? image = photo is null ? null : FocusPhotoRenderer.Render(photo.Bytes, box);
        return image is null ? NotFound() : File(image, "image/jpeg");
    }
}
