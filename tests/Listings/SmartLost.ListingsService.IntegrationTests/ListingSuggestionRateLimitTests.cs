using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Api;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using Testcontainers.Redis;
using Xunit;

namespace SmartLost.ListingsService.IntegrationTests;

public sealed class ListingSuggestionRateLimitTests
{
    private const string SigningKey = "test-only-listings-signing-key-for-rate-limiting";

    [Fact]
    public async Task ReplicasShareOneAtomicUserBudgetAndTheSameCursorCanBeRetried()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await using RedisContainer redis = new RedisBuilder("redis:8.8.4-alpine").Build();
        await redis.StartAsync(timeout.Token);
        var reader = new FeedFixture();
        await using var first = new ApiFactory(redis.GetConnectionString(), reader);
        await using var second = new ApiFactory(redis.GetConnectionString(), reader);
        using HttpClient firstClient = first.CreateClient();
        using HttpClient secondClient = second.CreateClient();
        var owner = Guid.NewGuid();
        var listing = Guid.NewGuid();
        var otherListing = Guid.NewGuid();
        const string Cursor = "opaque-page-position";
        string resume = Route(listing) + "?cursor=" + Cursor;

        using HttpResponseMessage anonymous = await firstClient.GetAsync(Route(listing), timeout.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        SignIn(firstClient, owner);
        SignIn(secondClient, owner);
        using HttpResponseMessage initial = await firstClient.GetAsync(Route(listing), timeout.Token);
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);

        // Two requests on different replicas compete for the final token.
        HttpResponseMessage[] concurrent = await Task.WhenAll(firstClient.GetAsync(Route(listing), timeout.Token),
            secondClient.GetAsync(Route(otherListing), timeout.Token));
        try
        {
            Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.TooManyRequests);
        }
        finally
        {
            foreach (HttpResponseMessage response in concurrent)
            {
                response.Dispose();
            }
        }

        int matchingBefore = reader.MatchingCalls.Count;
        int listingsBefore = reader.ListingReads;
        Assert.Equal(2, matchingBefore);
        using HttpResponseMessage denied = await secondClient.GetAsync(resume, timeout.Token);
        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
        Assert.Equal(429, (await denied.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(cancellationToken: timeout.Token)).GetProperty("status").GetInt32());
        TimeSpan retry = denied.Headers.RetryAfter?.Delta ?? TimeSpan.Zero;
        Assert.InRange(retry, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4));
        Assert.Equal(matchingBefore, reader.MatchingCalls.Count);
        Assert.Equal(listingsBefore, reader.ListingReads);

        using HttpClient otherUser = second.CreateClient();
        SignIn(otherUser, Guid.NewGuid());
        using HttpResponseMessage independent = await otherUser.GetAsync(Route(listing), timeout.Token);
        Assert.Equal(HttpStatusCode.OK, independent.StatusCode);
        using HttpResponseMessage thumbnail = await firstClient.GetAsync(
            Route(listing) + FormattableString.Invariant($"/{Guid.NewGuid():D}/thumbnail?photoId={Guid.NewGuid():D}&photoRevision=1"), timeout.Token);
        Assert.Equal(HttpStatusCode.NotFound, thumbnail.StatusCode);

        await Task.Delay(retry, timeout.Token);
        using HttpResponseMessage resumed = await secondClient.GetAsync(resume, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        Assert.Equal((listing, Cursor), Assert.Single(reader.MatchingCalls, call => call.Cursor is not null));
    }

    [Fact]
    public async Task ConfiguredRedisOutageStopsTheFeedBeforeMatching()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await using RedisContainer redis = new RedisBuilder("redis:8.8.4-alpine").Build();
        await redis.StartAsync(timeout.Token);
        var reader = new FeedFixture();
        await using var api = new ApiFactory(redis.GetConnectionString(), reader);
        using HttpClient client = api.CreateClient();
        SignIn(client, Guid.NewGuid());
        string route = Route(Guid.NewGuid());
        using HttpResponseMessage initial = await client.GetAsync(route, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);

        await redis.StopAsync(timeout.Token);
        int listingReads = reader.ListingReads;
        using HttpResponseMessage unavailable = await client.GetAsync(route, timeout.Token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.NotNull(unavailable.Headers.RetryAfter?.Delta);
        Assert.Equal(listingReads, reader.ListingReads);
        Assert.Single(reader.MatchingCalls);
    }

    private static string Route(Guid listing)
    {
        return $"/api/listings/{listing:D}/suggestions";
    }

    private static void SignIn(HttpClient client, Guid owner)
    {
        var jwt = new JwtSecurityToken("AuthService", "AuthService", [new Claim("sub", owner.ToString())],
            expires: DateTime.UtcNow.AddMinutes(2), signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
    }

    private sealed class ApiFactory(string redis, FeedFixture reader) : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:ListingsDatabase"] = "Host=localhost;Database=unused",
                ["ConnectionStrings:Redis"] = redis,
                ["Jwt:SigningKey"] = SigningKey,
                ["RateLimiting:Policies:listing-suggestions:Capacity"] = "2",
                ["RateLimiting:Policies:listing-suggestions:RefillInterval"] = "00:00:04",
                ["SeedData:Enabled"] = "false"
            }));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IMatchingVisualReader>(reader);
                services.AddSingleton<ISuggestionStore>(reader);
            });
        }
    }

    private sealed class FeedFixture : IMatchingVisualReader, ISuggestionStore
    {
        private readonly PhotoDto _source = new(Guid.NewGuid(), "image/png", 32, 1);
        private int _listingReads;

        public ConcurrentQueue<(Guid Listing, string? Cursor)> MatchingCalls { get; } = new();

        public int ListingReads => Volatile.Read(ref _listingReads);

        public Task<VisualSuggestionsResponse> ReadAsync(Guid listingId, int sourceRevision, int pageSize, string? cursor, CancellationToken token)
        {
            MatchingCalls.Enqueue((listingId, cursor));
            return Task.FromResult(new VisualSuggestionsResponse(VisualSuggestionStatus.Ready, listingId, sourceRevision, _source.Id, _source.Revision, [], null));
        }

        public Task<SuggestionUpdatesDto> ReadUpdatesAsync(Guid listingId, int sourceRevision, CancellationToken token)
        {
            return Task.FromResult(new SuggestionUpdatesDto("0"));
        }

        public Task<SuggestionSnapshot?> ReadAsync(Guid ownerId, Guid listingId, Guid[] candidateIds, CancellationToken token)
        {
            Interlocked.Increment(ref _listingReads);
            return Task.FromResult<SuggestionSnapshot?>(new SuggestionSnapshot(new SuggestionSource(1, _source, true), []));
        }

        public Task DismissAsync(SuggestionDismissal dismissal, CancellationToken token)
        {
            throw new NotSupportedException();
        }

        public Task<bool> CanReadThumbnailAsync(Guid ownerId, Guid listingId, Guid candidateId, Guid photoId, int photoRevision, CancellationToken token)
        {
            return Task.FromResult(false);
        }
    }
}
