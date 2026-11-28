using Microsoft.AspNetCore.Mvc;
using SmartLost.BuildingBlocks.AspNetCore.Authentication;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Infrastructure.Focus;

namespace SmartLost.MatchingService.Api.Controllers;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("internal/matching/listings/{listingId:guid}/photos/{photoId:guid}/{photoRevision:int:min(1)}/focus")]
public sealed class InternalPhotoFocusController(PhotoFocusStore store, IConfiguration config) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Read(Guid listingId, Guid photoId, int photoRevision, Guid? operationId, CancellationToken token)
    {
        if (!HasServiceKey())
        {
            return Unauthorized();
        }
        return Ok(await store.ReadAsync(new DraftPhotoTarget(listingId, photoId, photoRevision), operationId, token));
    }

    [HttpPost]
    public async Task<IActionResult> Submit(Guid listingId, Guid photoId, int photoRevision, FocusRequest request, CancellationToken token)
    {
        if (!HasServiceKey())
        {
            return Unauthorized();
        }
        if (listingId == Guid.Empty || photoId == Guid.Empty || !request.IsValid())
        {
            return BadRequest();
        }
        FocusOverview? overview = await store.SubmitAsync(new DraftPhotoTarget(listingId, photoId, photoRevision), request, token);
        return overview is null ? Conflict() : Accepted(overview);
    }

    private bool HasServiceKey()
    {
        return ServiceAccessKey.Matches(Request, "X-Listings-Photo-Key", config["ListingsPhotos:ApiKey"]);
    }
}
