using MediatR;
using SmartLost.BuildingBlocks.Application.Authorization;
using SmartLost.BuildingBlocks.Application.Transactions;
using SmartLost.BuildingBlocks.Core.Results;

namespace SmartLost.ListingsService.Application.Commands.SendMatchChatMessage;

[Authorize]
public sealed record SendMatchChatMessageCommand(Guid DecisionId, Guid ClientMessageId, string? Text) : IRequest<Result>, ITransactionalCommand;
