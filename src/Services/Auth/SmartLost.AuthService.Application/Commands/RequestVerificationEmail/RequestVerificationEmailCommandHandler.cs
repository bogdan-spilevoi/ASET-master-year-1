using MediatR;
using SmartLost.AuthService.Application.Interfaces;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;

namespace SmartLost.AuthService.Application.Commands.RequestVerificationEmail;

public sealed class RequestVerificationEmailCommandHandler(ICurrentUser currentUser, IVerificationEmailRequester requester)
    : IRequestHandler<RequestVerificationEmailCommand, Result>
{
    public async Task<Result> Handle(RequestVerificationEmailCommand request, CancellationToken cancellationToken)
    {
        await requester.RequestAsync(currentUser.GetRequiredUserId(), cancellationToken);
        return Result.Success();
    }
}
