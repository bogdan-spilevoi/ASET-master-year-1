using MediatR;
using Microsoft.AspNetCore.Mvc;
using SmartLost.BuildingBlocks.AspNetCore.Authentication;
using SmartLost.MatchingService.Api.Results;
using SmartLost.MatchingService.Application.Queries.GetVisualSuggestions;

namespace SmartLost.MatchingService.Api.Controllers;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("internal/matching/listings/{listingId:guid}/visual-suggestions")]
public sealed class InternalVisualSuggestionsController(ISender sender, IConfiguration config) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid listingId, [FromQuery] int expectedSourceRevision,
        [FromQuery] int pageSize = 20, [FromQuery] string? cursor = null, CancellationToken cancellationToken = default)
    {
        if (!ServiceAccessKey.Matches(Request, "X-Listings-Photo-Key", config["ListingsPhotos:ApiKey"]))
        {
            return Unauthorized();
        }

        return this.ToMatchingActionResult(await sender.Send(
            new GetVisualSuggestionsQuery(listingId, expectedSourceRevision, pageSize, cursor), cancellationToken));
    }
}
