namespace SmartLost.AuthService.Api.Contracts;

public sealed record BrowserAuthResponse(Guid UserId, string UserName, string Email, DateTime ExpiresAtUtc,
    DateTime RefreshTokenExpiresAtUtc);
