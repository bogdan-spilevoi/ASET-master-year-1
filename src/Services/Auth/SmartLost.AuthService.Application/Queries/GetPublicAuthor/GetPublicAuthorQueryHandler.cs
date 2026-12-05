using MediatR;
using SmartLost.AuthService.Application.Contracts;
using SmartLost.AuthService.Application.Interfaces;
using SmartLost.BuildingBlocks.Core.Results;

namespace SmartLost.AuthService.Application.Queries.GetPublicAuthor;

public sealed class GetPublicAuthorQueryHandler(IUserProfileReader profiles)
    : IRequestHandler<GetPublicAuthorQuery, Result<PublicAuthorDto>>
{
    public async Task<Result<PublicAuthorDto>> Handle(GetPublicAuthorQuery request, CancellationToken cancellationToken)
    {
        CurrentUserDetails user = await profiles.GetAsync(request.AuthorId, cancellationToken);
        return Result<PublicAuthorDto>.Success(new PublicAuthorDto(user.UserName, user.EmailConfirmed));
    }
}
