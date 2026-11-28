using MediatR;
using SmartLost.BuildingBlocks.Application.Authorization;
using SmartLost.BuildingBlocks.Application.Transactions;
using SmartLost.BuildingBlocks.Core.Results;

namespace SmartLost.AuthService.Application.Commands.RequestVerificationEmail;

[Authorize]
public sealed record RequestVerificationEmailCommand : IRequest<Result>, ITransactionalCommand;
