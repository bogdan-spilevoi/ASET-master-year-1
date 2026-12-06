using MediatR;
using SmartLost.BuildingBlocks.Application.Authorization;
using SmartLost.BuildingBlocks.Application.Transactions;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Application.Commands.RespondToMatch;

[Authorize]
public sealed record RespondToMatchCommand(Guid DecisionId, bool Approve) : IRequest<Result<DecisionDto>>, ITransactionalCommand;
