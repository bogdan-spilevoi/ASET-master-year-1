using MediatR;
using Microsoft.AspNetCore.Mvc;
using SmartLost.BuildingBlocks.AspNetCore.Authentication;
using SmartLost.BuildingBlocks.AspNetCore.Results;
using SmartLost.MatchingService.Application.Queries.GetSuggestionUpdates;

namespace SmartLost.MatchingService.Api.Controllers;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("internal/matching/listings/{listingId:guid}/suggestion-updates")]
public sealed class InternalSuggestionUpdatesController(ISender sender, IConfiguration config) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid listingId, [FromQuery] int revision, CancellationToken cancellationToken)
    {
        if (!ServiceAccessKey.Matches(Request, "X-Listings-Photo-Key", config["ListingsPhotos:ApiKey"]))
        {
            return Unauthorized();
        }

        return this.ToActionResult(await sender.Send(new GetSuggestionUpdatesQuery(listingId, revision), cancellationToken));
    }
}
