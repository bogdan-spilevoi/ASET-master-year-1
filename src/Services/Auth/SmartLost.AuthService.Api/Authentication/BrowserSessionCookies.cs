using System.Net;
using SmartLost.AuthService.Application.Contracts;
using SmartLost.BuildingBlocks.AspNetCore.Authentication;

namespace SmartLost.AuthService.Api.Authentication;

internal static class BrowserSessionCookies
{
    public static void Set(HttpContext context, AuthResponse session)
    {
        bool secure = RequiresSecureCookie(context);
        context.Response.Cookies.Append(BrowserSessionTransport.AccessCookieName, session.AccessToken,
            Options(BrowserSessionTransport.AccessCookiePath, secure, session.ExpiresAtUtc));
        context.Response.Cookies.Append(BrowserSessionTransport.RefreshCookieName, session.RefreshToken,
            Options(BrowserSessionTransport.RefreshCookiePath, secure, session.RefreshTokenExpiresAtUtc));
    }

    public static void Clear(HttpContext context)
    {
        bool secure = RequiresSecureCookie(context);
        context.Response.Cookies.Delete(BrowserSessionTransport.AccessCookieName,
            Options(BrowserSessionTransport.AccessCookiePath, secure));
        context.Response.Cookies.Delete(BrowserSessionTransport.RefreshCookieName,
            Options(BrowserSessionTransport.RefreshCookiePath, secure));
    }

    private static CookieOptions Options(string path, bool secure, DateTimeOffset? expires = null)
    {
        return new CookieOptions
        {
            Path = path,
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Strict,
            IsEssential = true,
            Expires = expires
        };
    }

    private static bool RequiresSecureCookie(HttpContext context)
    {
        if (context.Request.IsHttps || !context.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment())
        {
            return true;
        }

        string host = context.Request.Host.Host.Trim('[', ']');
        bool loopback = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(host, out IPAddress? address) && IPAddress.IsLoopback(address));
        return !loopback;
    }
}
