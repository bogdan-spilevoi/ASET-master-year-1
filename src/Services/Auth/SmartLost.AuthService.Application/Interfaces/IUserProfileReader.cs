using SmartLost.AuthService.Application.Contracts;

namespace SmartLost.AuthService.Application.Interfaces;

public interface IUserProfileReader
{
    Task<CurrentUserDetails> GetAsync(Guid userId, CancellationToken cancellationToken);
}
