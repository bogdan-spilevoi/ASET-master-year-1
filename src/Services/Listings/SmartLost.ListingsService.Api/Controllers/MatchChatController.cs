using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartLost.BuildingBlocks.AspNetCore.Results;
using SmartLost.ListingsService.Api.Contracts;
using SmartLost.ListingsService.Application.Commands.SendMatchChatMessage;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Queries.GetMatchChat;

namespace SmartLost.ListingsService.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/match-decisions/{id:guid}/messages")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MatchChatController(ISender sender) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<MatchChatPageDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, [FromQuery] long? before, [FromQuery] long? after, CancellationToken token)
    {
        return this.ToActionResult(await sender.Send(new GetMatchChatQuery(id, before, after), token));
    }

    [HttpPost]
    [RequestSizeLimit(8192)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Send(Guid id, SendMatchChatMessageRequest body, CancellationToken token)
    {
        return this.ToActionResult(await sender.Send(new SendMatchChatMessageCommand(id, body.ClientMessageId, body.Text), token));
    }
}
