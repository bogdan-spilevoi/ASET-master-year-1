using Microsoft.EntityFrameworkCore;
using SmartLost.AuthService.Application.Contracts;
using SmartLost.AuthService.Application.Interfaces;
using SmartLost.AuthService.Domain.Errors;
using SmartLost.BuildingBlocks.Core.Exceptions;

namespace SmartLost.AuthService.Infrastructure.Persistence;

public sealed class UserProfileReader(AuthDbContext db) : IUserProfileReader
{
    public async Task<CurrentUserDetails> GetAsync(Guid userId, CancellationToken cancellationToken)
    {
        return await db.Users.Where(user => user.Id == userId)
            .Select(user => new CurrentUserDetails(user.Id, user.UserName, user.Email, user.EmailConfirmed))
            .SingleOrDefaultAsync(cancellationToken) ?? throw new DomainException(AuthErrors.UserNotFound);
    }
}
