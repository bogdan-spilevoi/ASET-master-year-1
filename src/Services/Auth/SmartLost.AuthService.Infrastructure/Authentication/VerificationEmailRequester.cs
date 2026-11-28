using Microsoft.EntityFrameworkCore;
using SmartLost.AuthService.Application.Interfaces;
using SmartLost.AuthService.Domain.Entities;
using SmartLost.AuthService.Domain.Errors;
using SmartLost.AuthService.Infrastructure.Persistence;
using SmartLost.BuildingBlocks.Core.Exceptions;

namespace SmartLost.AuthService.Infrastructure.Authentication;

public sealed class VerificationEmailRequester(AuthDbContext db, IEmailConfirmationService confirmation) : IVerificationEmailRequester
{
    public async Task RequestAsync(Guid userId, CancellationToken cancellationToken)
    {
        // Serialize requests for this account across replicas inside the command transaction.
        IQueryable<UserAccount> accounts = db.Database.IsNpgsql()
            ? db.Users.FromSqlInterpolated($"""SELECT * FROM "Users" WHERE "Id" = {userId} FOR UPDATE""")
            : db.Users;
        UserAccount user = await accounts.SingleOrDefaultAsync(account => account.Id == userId, cancellationToken)
            ?? throw new DomainException(AuthErrors.UserNotFound);
        if (user.EmailConfirmed)
        {
            return;
        }

        DateTime cutoff = DateTime.UtcNow.AddMinutes(-1);
        if (!await db.EmailConfirmationTokens.AnyAsync(token => token.UserId == userId && token.CreatedAtUtc > cutoff, cancellationToken))
        {
            await confirmation.EnqueueConfirmationAsync(user, cancellationToken);
        }
    }
}
