using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace SmartLost.BuildingBlocks.AspNetCore.Authentication;

public static class BrowserSessionTransport
{
    public const string HeaderName = "X-SmartLost-Session";
    public const string UserHeaderName = "X-SmartLost-User";
    public const string AccessCookieName = "smartlost-access";
    public const string RefreshCookieName = "smartlost-refresh";
    public const string AccessCookiePath = "/api";
    public const string RefreshCookiePath = "/api/auth";

    public static bool IsRequested(HttpRequest request)
    {
        return request.Headers.TryGetValue(HeaderName, out StringValues mode) && mode.Count == 1 &&
            string.Equals(mode[0], "browser", StringComparison.Ordinal);
    }

    public static bool IsSameOrigin(HttpRequest request)
    {
        // The custom header requires a preflight across origins. Cookie mode also rejects
        // cross-origin browser metadata so an added CORS policy cannot opt this flow in.
        bool hasFetchSite = request.Headers.TryGetValue("Sec-Fetch-Site", out StringValues fetchSite);
        if (hasFetchSite &&
            (fetchSite.Count != 1 || !string.Equals(fetchSite[0], "same-origin", StringComparison.Ordinal)))
        {
            return false;
        }

        if (!request.Headers.TryGetValue(HeaderNames.Origin, out StringValues originHeaders))
        {
            return true;
        }

        if (originHeaders.Count != 1 || !Uri.TryCreate(originHeaders[0], UriKind.Absolute, out Uri? origin) ||
            origin.Scheme is not ("http" or "https") || origin.UserInfo.Length != 0 || origin.PathAndQuery != "/" ||
            origin.Fragment.Length != 0)
        {
            return false;
        }

        // Modern browsers confirm same-origin at an HTTPS edge even when it forwards over HTTP.
        bool schemeMatches = origin.Scheme == request.Scheme ||
            (hasFetchSite && origin.Scheme == "https" && request.Scheme == "http");
        return schemeMatches && Uri.TryCreate($"{origin.Scheme}://{request.Host}", UriKind.Absolute, out Uri? target) &&
            string.Equals(origin.IdnHost, target.IdnHost, StringComparison.OrdinalIgnoreCase) && origin.Port == target.Port;
    }

    public static string? ReadAccessToken(HttpRequest request)
    {
        // Explicit Authorization keeps the normal bearer contract for API clients.
        return !request.Headers.ContainsKey(HeaderNames.Authorization) && IsRequested(request) &&
            TryReadExpectedUser(request, out _) && IsSameOrigin(request)
            ? request.Cookies[AccessCookieName]
            : null;
    }

    public static bool HasExpectedUser(HttpRequest request, ClaimsPrincipal? principal)
    {
        if (request.Headers.ContainsKey(HeaderNames.Authorization))
        {
            return true;
        }

        // A tab can retain another user's UI after the shared cookie changes.
        string? subject = principal?.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal?.FindFirstValue("sub");
        return TryReadExpectedUser(request, out Guid expected) && Guid.TryParse(subject, out Guid actual) && expected == actual;
    }

    private static bool TryReadExpectedUser(HttpRequest request, out Guid expected)
    {
        return Guid.TryParse(request.Headers[UserHeaderName], out expected) && expected != Guid.Empty;
    }
}
