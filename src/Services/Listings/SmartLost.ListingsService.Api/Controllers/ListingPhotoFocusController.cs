using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartLost.BuildingBlocks.AspNetCore.Results;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Api.Contracts;
using SmartLost.ListingsService.Api.Photos;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Application.Queries.GetOwnedFocusPhoto;

namespace SmartLost.ListingsService.Api.Controllers;

[Authorize]
[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/listings/{listingId:guid}/focus/{photoId:guid}/{revision:int:min(1)}")]
public sealed class ListingPhotoFocusController(ISender sender, IDraftPhotoStore photos, IMatchingFocusClient matching) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<FocusOverview>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(Guid listingId, Guid photoId, int revision, Guid? operationId, CancellationToken token)
    {
        Result<DraftPhotoTarget> target = await AuthorizePhotoAsync(listingId, photoId, revision, token);
        return target.IsFailure ? this.ToActionResult(target) :
            this.ToActionResult(await matching.ReadAsync(target.Value, operationId, token));
    }

    [HttpGet("photo")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview(Guid listingId, Guid photoId, int revision, CancellationToken token)
    {
        Result<DraftPhotoTarget> target = await AuthorizePhotoAsync(listingId, photoId, revision, token);
        if (target.IsFailure)
        {
            return this.ToActionResult(target);
        }

        PrivatePhotoDto? photo = await photos.ReadAsync(listingId, photoId, revision, token);
        byte[]? upright = photo is null ? null : FocusPhotoRenderer.Render(photo.Bytes);
        return upright is null ? NotFound() : File(upright, "image/jpeg");
    }

    [HttpPost("proposals")]
    [ProducesResponseType<FocusOverview>(StatusCodes.Status202Accepted)]
    public Task<IActionResult> Propose(Guid listingId, Guid photoId, int revision, ProposeFocusRequest request, CancellationToken token)
    {
        return SubmitAsync(listingId, photoId, revision, new FocusRequest(request.OperationId, Hint: request.Hint), token);
    }

    [HttpPut("selection")]
    [ProducesResponseType<FocusOverview>(StatusCodes.Status202Accepted)]
    public Task<IActionResult> Confirm(Guid listingId, Guid photoId, int revision, ConfirmFocusRequest request, CancellationToken token)
    {
        return request.Box is null ? Task.FromResult<IActionResult>(BadRequest("A confirmed box is required.")) :
            SubmitAsync(listingId, photoId, revision,
                new FocusRequest(request.OperationId, request.Box, ExpectedSelectionId: request.ExpectedSelectionId), token);
    }

    private async Task<IActionResult> SubmitAsync(Guid listingId, Guid photoId, int revision, FocusRequest request, CancellationToken token)
    {
        if (!request.IsValid())
        {
            return BadRequest("Supply a new operation ID and valid focus coordinates or description.");
        }
        Result<DraftPhotoTarget> target = await AuthorizePhotoAsync(listingId, photoId, revision, token);
        return target.IsFailure ? this.ToActionResult(target) :
            this.ToActionResult(await matching.SubmitAsync(target.Value, request, token), StatusCodes.Status202Accepted);
    }

    private Task<Result<DraftPhotoTarget>> AuthorizePhotoAsync(Guid listingId, Guid photoId, int revision, CancellationToken token)
    {
        return sender.Send(new GetOwnedFocusPhotoQuery(new DraftPhotoTarget(listingId, photoId, revision)), token);
    }
}
