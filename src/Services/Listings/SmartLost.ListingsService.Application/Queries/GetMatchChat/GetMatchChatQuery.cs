using MediatR;
using SmartLost.BuildingBlocks.Application.Authorization;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Application.Queries.GetMatchChat;

[Authorize]
public sealed record GetMatchChatQuery(Guid DecisionId, long? Before, long? After) : IRequest<Result<MatchChatPageDto>>;
