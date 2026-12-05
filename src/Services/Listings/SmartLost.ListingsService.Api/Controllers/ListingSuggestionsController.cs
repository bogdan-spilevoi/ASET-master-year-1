using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartLost.BuildingBlocks.AspNetCore.RateLimiting;
using SmartLost.BuildingBlocks.AspNetCore.Results;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Api.Contracts;
using SmartLost.ListingsService.Application.Commands.DismissSuggestion;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Queries.GetListingSuggestions;
using SmartLost.ListingsService.Application.Queries.GetSuggestionThumbnail;
using SmartLost.ListingsService.Application.Queries.GetSuggestionUpdates;

namespace SmartLost.ListingsService.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/listings/{id:guid}/suggestions")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ListingSuggestionsController(ISender sender) : ControllerBase
{
    internal const string ReadPolicy = "listing-suggestions";
    internal const string UpdatesPolicy = "listing-suggestion-updates";

    [HttpGet]
    [RateLimitPolicy(ReadPolicy)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<SuggestionFeedDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, [FromQuery] string? cursor, CancellationToken token)
    {
        return this.ToActionResult(await sender.Send(new GetListingSuggestionsQuery(id, cursor), token));
    }

    [HttpGet("updates")]
    [RateLimitPolicy(UpdatesPolicy)]
    [ProducesResponseType<SuggestionUpdatesDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Updates(Guid id, CancellationToken token)
    {
        return this.ToActionResult(await sender.Send(new GetSuggestionUpdatesQuery(id), token));
    }

    [HttpPut("{candidateId:guid}/dismissal")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Dismiss(Guid id, Guid candidateId, DismissSuggestionRequest body, CancellationToken token)
    {
        return this.ToActionResult(await sender.Send(new DismissSuggestionCommand(id, candidateId, body.SourcePhotoId,
            body.SourcePhotoRevision, body.CandidatePhotoId, body.CandidatePhotoRevision), token));
    }

    [HttpGet("{candidateId:guid}/thumbnail")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Thumbnail(Guid id, Guid candidateId, [FromQuery] Guid photoId, [FromQuery] int photoRevision,
        CancellationToken token)
    {
        Result<PhotoContentDto> result = await sender.Send(new GetSuggestionThumbnailQuery(id, candidateId, photoId, photoRevision), token);
        if (result.IsFailure)
        {
            return this.ToActionResult(result);
        }

        return File(result.Value.Bytes, result.Value.MediaType);
    }
}
