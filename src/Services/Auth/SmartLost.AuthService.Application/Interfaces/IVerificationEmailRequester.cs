namespace SmartLost.AuthService.Application.Interfaces;

public interface IVerificationEmailRequester
{
    Task RequestAsync(Guid userId, CancellationToken cancellationToken);
}
