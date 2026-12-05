using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Net.Http.Headers;
using SmartLost.AuthService.Api.Contracts;
using SmartLost.AuthService.Application.Contracts;
using SmartLost.BuildingBlocks.AspNetCore.Authentication;
using Xunit;

namespace SmartLost.AuthService.UnitTests;

public sealed class BrowserSessionTests
{
    [Theory]
    [InlineData("https://smartlost.example", true)]
    [InlineData("http://localhost:4200", false)]
    public async Task BrowserSessionWorksWithCookiesOnlyAndRevokesOnLogout(string address, bool secure)
    {
        using AuthApiFactory factory = new();
        using HttpClient browser = CreateBrowser(factory, address, handleCookies: true);
        var account = new RegisterRequest
        {
            UserName = "cookie-user",
            Email = "browser@example.com",
            Password = "ValidPassword123!"
        };

        using HttpResponseMessage registration = await browser.PostAsJsonAsync("/api/auth/register", account);
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        Guid userId = await ReadBrowserMetadata(registration);
        AssertSessionCookies(registration, secure);

        using HttpResponseMessage login = await browser.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Email = account.Email, Password = account.Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(userId, await ReadBrowserMetadata(login));
        (string access, string refresh) = AssertSessionCookies(login, secure);

        using HttpResponseMessage profile = await ReadProfile(browser, userId);
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        Assert.Equal(userId, (await profile.Content.ReadFromJsonAsync<CurrentUserResponse>())!.UserId);
        using HttpResponseMessage staleTab = await ReadProfile(browser, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Unauthorized, staleTab.StatusCode);

        using HttpResponseMessage restoration = await browser.PostAsync("/api/auth/refresh", null);
        Assert.Equal(HttpStatusCode.OK, restoration.StatusCode);
        Assert.Equal(userId, await ReadBrowserMetadata(restoration));
        (string rotatedAccess, string rotatedRefresh) = AssertSessionCookies(restoration, secure);
        Assert.NotEqual(access, rotatedAccess);
        Assert.NotEqual(refresh, rotatedRefresh);

        using HttpResponseMessage logout = await browser.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        AssertClearedCookies(logout, secure);
        using HttpResponseMessage signedOut = await ReadProfile(browser, userId);
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);

        using HttpClient revokedSession = CreateBrowser(factory, address, handleCookies: false);
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/auth/refresh");
        request.Headers.Add(HeaderNames.Cookie, $"{BrowserSessionTransport.RefreshCookieName}={rotatedRefresh}");
        using HttpResponseMessage revoked = await revokedSession.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        AssertClearedCookies(revoked, secure);
        using HttpResponseMessage repeatedLogout = await browser.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, repeatedLogout.StatusCode);
    }

    [Theory]
    [InlineData("https://other.example", "same-origin")]
    [InlineData("https://smartlost.example:8443", "same-origin")]
    [InlineData("http://smartlost.example", "same-origin")]
    [InlineData("https://smartlost.example", "same-site")]
    [InlineData("null", "cross-site")]
    public async Task CrossOriginBrowserRequestsCannotRotateOrClearCookies(string origin, string site)
    {
        using AuthApiFactory factory = new();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://smartlost.example"),
            HandleCookies = false
        });
        client.DefaultRequestHeaders.Add(BrowserSessionTransport.HeaderName, "browser");
        client.DefaultRequestHeaders.Add(HeaderNames.Origin, origin);
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", site);

        using HttpResponseMessage refresh = await client.PostAsync("/api/auth/refresh", null);
        using HttpResponseMessage logout = await client.PostAsync("/api/auth/logout", null);
        using HttpResponseMessage login = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Email = "browser@example.com", Password = "ValidPassword123!" });
        Assert.All<HttpResponseMessage>([refresh, logout, login], response =>
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.False(response.Headers.Contains(HeaderNames.SetCookie));
        });
    }

    [Fact]
    public async Task LegacyClientsKeepJsonTokenContractAndBrowserRefreshNeedsCookie()
    {
        using AuthApiFactory factory = new();
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest
        {
            UserName = "legacy-user",
            Email = "legacy@example.com",
            Password = "ValidPassword123!"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AuthResponse tokens = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.NotEmpty(tokens.AccessToken);
        Assert.NotEmpty(tokens.RefreshToken);
        Assert.False(response.Headers.Contains(HeaderNames.SetCookie));

        using HttpRequestMessage request = new(HttpMethod.Get, "/api/auth/me");
        request.Headers.Add(HeaderNames.Cookie, $"{BrowserSessionTransport.AccessCookieName}={tokens.AccessToken}");
        using HttpResponseMessage withoutOptIn = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, withoutOptIn.StatusCode);

        using HttpResponseMessage missingJson = await client.PostAsync("/api/auth/refresh", null);
        Assert.Equal(HttpStatusCode.BadRequest, missingJson.StatusCode);
        using HttpClient browser = CreateBrowser(factory, "https://smartlost.example", handleCookies: false);
        using HttpResponseMessage missingCookie = await browser.PostAsync("/api/auth/refresh", null);
        Assert.Equal(HttpStatusCode.Unauthorized, missingCookie.StatusCode);
    }

    private static HttpClient CreateBrowser(AuthApiFactory factory, string address, bool handleCookies)
    {
        var uri = new Uri(address);
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = uri,
            HandleCookies = handleCookies
        });
        client.DefaultRequestHeaders.Add(BrowserSessionTransport.HeaderName, "browser");
        client.DefaultRequestHeaders.Add(HeaderNames.Origin, uri.GetLeftPart(UriPartial.Authority));
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        return client;
    }

    private static async Task<HttpResponseMessage> ReadProfile(HttpClient browser, Guid userId)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/auth/me");
        request.Headers.Add(BrowserSessionTransport.UserHeaderName, userId.ToString());
        return await browser.SendAsync(request);
    }

    private static async Task<Guid> ReadBrowserMetadata(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement body = document.RootElement;
        Assert.False(body.TryGetProperty("accessToken", out _));
        Assert.False(body.TryGetProperty("refreshToken", out _));
        Assert.True(body.GetProperty("expiresAtUtc").GetDateTime() > DateTime.UtcNow);
        Assert.True(body.GetProperty("refreshTokenExpiresAtUtc").GetDateTime() > DateTime.UtcNow);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return body.GetProperty("userId").GetGuid();
    }

    private static (string Access, string Refresh) AssertSessionCookies(HttpResponseMessage response, bool secure)
    {
        (SetCookieHeaderValue access, SetCookieHeaderValue refresh) = ReadCookies(response, secure);
        Assert.True(access.Expires > DateTimeOffset.UtcNow);
        Assert.True(refresh.Expires > access.Expires);
        Assert.False(string.IsNullOrEmpty(access.Value.Value));
        Assert.False(string.IsNullOrEmpty(refresh.Value.Value));
        return (access.Value.Value!, refresh.Value.Value!);
    }

    private static void AssertClearedCookies(HttpResponseMessage response, bool secure)
    {
        (SetCookieHeaderValue access, SetCookieHeaderValue refresh) = ReadCookies(response, secure);
        Assert.True(access.Expires <= DateTimeOffset.UtcNow);
        Assert.True(refresh.Expires <= DateTimeOffset.UtcNow);
        Assert.Equal(string.Empty, access.Value.Value);
        Assert.Equal(string.Empty, refresh.Value.Value);
    }

    private static (SetCookieHeaderValue Access, SetCookieHeaderValue Refresh) ReadCookies(HttpResponseMessage response, bool secure)
    {
        IList<SetCookieHeaderValue> cookies = SetCookieHeaderValue.ParseList([.. response.Headers.GetValues(HeaderNames.SetCookie)]);
        Assert.Equal(2, cookies.Count);
        Assert.All(cookies, cookie =>
        {
            Assert.True(cookie.HttpOnly);
            Assert.Equal(secure, cookie.Secure);
            Assert.Equal(SameSiteMode.Strict, cookie.SameSite);
            Assert.False(cookie.Domain.HasValue);
        });
        SetCookieHeaderValue access = Assert.Single(cookies, cookie => cookie.Name == BrowserSessionTransport.AccessCookieName);
        SetCookieHeaderValue refresh = Assert.Single(cookies, cookie => cookie.Name == BrowserSessionTransport.RefreshCookieName);
        Assert.Equal(BrowserSessionTransport.AccessCookiePath, access.Path.Value);
        Assert.Equal(BrowserSessionTransport.RefreshCookiePath, refresh.Path.Value);
        return (access, refresh);
    }
}
