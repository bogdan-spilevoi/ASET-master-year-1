using MediatR;
using SmartLost.AuthService.Application.Contracts;
using SmartLost.AuthService.Application.Interfaces;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;

namespace SmartLost.AuthService.Application.Queries.GetCurrentUser;

public sealed class GetCurrentUserQueryHandler(ICurrentUser currentUser, IUserProfileReader profiles)
    : IRequestHandler<GetCurrentUserQuery, Result<CurrentUserDetails>>
{
    public async Task<Result<CurrentUserDetails>> Handle(GetCurrentUserQuery request, CancellationToken cancellationToken)
    {
        return Result<CurrentUserDetails>.Success(await profiles.GetAsync(currentUser.GetRequiredUserId(), cancellationToken));
    }
}
