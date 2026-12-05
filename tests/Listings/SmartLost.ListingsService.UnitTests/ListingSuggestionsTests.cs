using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using SkiaSharp;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Api;
using SmartLost.ListingsService.Api.Contracts;
using SmartLost.ListingsService.Api.Photos;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Infrastructure.Matching;
using SmartLost.ListingsService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.ListingsService.UnitTests;

public sealed class ListingSuggestionsTests
{
    [Fact]
    public async Task FeedRefillsAfterAnExplicitDismissalAndReportsUpstreamFailures()
    {
        using var factory = new ListingsApiFactory(seed: false);
        await using ListingsDbContext db = factory.CreateDbContext();
        var category = Category.Create("bag");
        Listing source = Add(db, ListingType.Lost, category);
        Listing first = Add(db, ListingType.Found, category);
        Listing next = Add(db, ListingType.Found, category);
        await db.SaveChangesAsync();

        bool refill = false;
        HttpStatusCode upstream = HttpStatusCode.OK;
        VisualSuggestionStatus status = VisualSuggestionStatus.Ready;
        using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(builder => builder
            .ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RateLimiting:Policies:listing-suggestions:Capacity"] = "20"
            }))
            .ConfigureTestServices(services =>
        {
            services.AddHttpClient<IMatchingVisualReader, MatchingVisualReader>().ConfigurePrimaryHttpMessageHandler(() =>
                new Ranker(request =>
                {
                    Assert.Equal(factory.PhotoReadKey, Assert.Single(request.Headers.GetValues("X-Listings-Photo-Key")));
                    Assert.Contains($"expectedSourceRevision={source.Revision}", request.RequestUri!.Query, StringComparison.Ordinal);
                    if (upstream != HttpStatusCode.OK)
                    {
                        return new HttpResponseMessage(upstream);
                    }

                    bool pastFirst = request.RequestUri.Query.Contains("cursor=resume%3A1", StringComparison.Ordinal);
                    Listing candidate = pastFirst ? next : first;
                    VisualSuggestion[] suggestions = status == VisualSuggestionStatus.Ready
                        ? [new VisualSuggestion(candidate.Id, candidate.Revision, candidate.Photo!.Id, candidate.Photo.Revision, 0.3)]
                        : [];
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new VisualSuggestionsResponse(status, source.Id, source.Revision,
                            source.Photo!.Id, source.Photo.Revision, suggestions, refill && !pastFirst ? "resume:1" : null))
                    };
                }));
        }));
        using HttpClient client = host.CreateClient();
        SignIn(client, factory, source.AuthorId);
        string route = $"/api/listings/{source.Id:D}/suggestions";

        SuggestionFeedDto initial = (await client.GetFromJsonAsync<SuggestionFeedDto>(route))!;
        SuggestedListingDto shown = Assert.Single(initial.Items);
        Assert.Equal(first.Id, shown.ListingId);
        using HttpResponseMessage thumbnail = await client.GetAsync(shown.ThumbnailUrl);
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
        using HttpResponseMessage stalePhoto = await client.GetAsync(shown.ThumbnailUrl.Replace("photoRevision=1", "photoRevision=2", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.NotFound, stalePhoto.StatusCode);
        Assert.Empty(await db.Set<SuggestionDismissal>().ToListAsync());
        var dismissal = new DismissSuggestionRequest(source.Photo!.Id, source.Photo.Revision, first.Photo!.Id, first.Photo.Revision);
        string dismissPath = $"{route}/{first.Id:D}/dismissal";
        using HttpResponseMessage saved = await client.PutAsJsonAsync(dismissPath, dismissal);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        using HttpResponseMessage repeated = await client.PutAsJsonAsync(dismissPath, dismissal);
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        Assert.Single(await db.Set<SuggestionDismissal>().ToListAsync());
        DismissSuggestionRequest oldPhoto = dismissal with
        {
            CandidatePhotoRevision = dismissal.CandidatePhotoRevision + 1
        };
        using HttpResponseMessage stale = await client.PutAsJsonAsync(dismissPath, oldPhoto);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(SuggestionFeedState.CaughtUp, (await client.GetFromJsonAsync<SuggestionFeedDto>(route))!.Status);

        refill = true;
        SuggestionFeedDto refilled = (await client.GetFromJsonAsync<SuggestionFeedDto>(route))!;
        Assert.Equal(next.Id, Assert.Single(refilled.Items).ListingId);
        Assert.Null(refilled.NextCursor);
        refill = false;
        Assert.Equal(SuggestionFeedState.EndOfResults, (await client.GetFromJsonAsync<SuggestionFeedDto>(route + "?cursor=end"))!.Status);
        status = VisualSuggestionStatus.Pending;
        Assert.Equal(SuggestionFeedState.Pending, (await client.GetFromJsonAsync<SuggestionFeedDto>(route))!.Status);
        status = VisualSuggestionStatus.Failed;
        Assert.Equal(SuggestionFeedState.Failed, (await client.GetFromJsonAsync<SuggestionFeedDto>(route))!.Status);

        foreach (HttpStatusCode error in new[] { HttpStatusCode.BadRequest, HttpStatusCode.Conflict, HttpStatusCode.ServiceUnavailable })
        {
            upstream = error;
            using HttpResponseMessage failure = await client.GetAsync(route + "?cursor=resume%3A1");
            Assert.Equal(error, failure.StatusCode);
        }

        Assert.Null(SuggestionThumbnail.Render([1, 2, 3]));
    }

    [Fact]
    public async Task SuggestionsAllowFoundDatesUpToThirtyDaysBeforeTheLostDate()
    {
        using var factory = new ListingsApiFactory(seed: false);
        await using ListingsDbContext db = factory.CreateDbContext();
        var category = Category.Create("bag");
        var lostDate = new DateOnly(2024, 6, 1);
        Listing lost = Add(db, ListingType.Lost, category, lostDate);
        Listing atBoundary = Add(db, ListingType.Found, category, lostDate.AddDays(-30));
        Listing tooEarly = Add(db, ListingType.Found, category, lostDate.AddDays(-31));
        await db.SaveChangesAsync();

        VisualSuggestion[] hits = [
            new VisualSuggestion(tooEarly.Id, tooEarly.Revision, tooEarly.Photo!.Id, tooEarly.Photo.Revision, 1),
            new VisualSuggestion(atBoundary.Id, atBoundary.Revision, atBoundary.Photo!.Id, atBoundary.Photo.Revision, 0.9)
        ];
        using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddHttpClient<IMatchingVisualReader, MatchingVisualReader>().ConfigurePrimaryHttpMessageHandler(() =>
                new Ranker(_ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new VisualSuggestionsResponse(VisualSuggestionStatus.Ready, lost.Id, lost.Revision,
                        lost.Photo!.Id, lost.Photo.Revision, hits, null))
                }))));
        using HttpClient client = host.CreateClient();
        SignIn(client, factory, lost.AuthorId);
        string feed = $"/api/listings/{lost.Id:D}/suggestions";

        SuggestionFeedDto page = (await client.GetFromJsonAsync<SuggestionFeedDto>(feed))!;
        SuggestedListingDto shown = Assert.Single(page.Items);
        Assert.Equal(atBoundary.Id, shown.ListingId);
        using HttpResponseMessage thumbnail = await client.GetAsync(shown.ThumbnailUrl);
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
        using HttpResponseMessage excludedThumbnail = await client.GetAsync($"{feed}/{tooEarly.Id:D}/thumbnail?photoId={tooEarly.Photo.Id:D}&photoRevision={tooEarly.Photo.Revision}");
        Assert.Equal(HttpStatusCode.NotFound, excludedThumbnail.StatusCode);

        using HttpResponseMessage dismissal = await client.PutAsJsonAsync($"{feed}/{atBoundary.Id:D}/dismissal", new DismissSuggestionRequest(
            lost.Photo!.Id, lost.Photo.Revision, atBoundary.Photo.Id, atBoundary.Photo.Revision));
        using HttpResponseMessage excludedDismissal = await client.PutAsJsonAsync($"{feed}/{tooEarly.Id:D}/dismissal", new DismissSuggestionRequest(
            lost.Photo.Id, lost.Photo.Revision, tooEarly.Photo.Id, tooEarly.Photo.Revision));
        Assert.Equal(HttpStatusCode.NoContent, dismissal.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, excludedDismissal.StatusCode);
        Assert.Single(await db.Set<SuggestionDismissal>().ToListAsync());
    }

    [Fact]
    public async Task FoundOwnerCannotReadOrReviewSuggestions()
    {
        using var factory = new ListingsApiFactory(seed: false);
        await using ListingsDbContext db = factory.CreateDbContext();
        var category = Category.Create("bag");
        Listing found = Add(db, ListingType.Found, category);
        Listing lost = Add(db, ListingType.Lost, category);
        await db.SaveChangesAsync();

        using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddHttpClient<IMatchingVisualReader, MatchingVisualReader>().ConfigurePrimaryHttpMessageHandler(() =>
                new Ranker(_ => throw new InvalidOperationException("Found sources must not call Matching.")))));
        using HttpClient client = host.CreateClient();
        SignIn(client, factory, found.AuthorId);

        string feed = $"/api/listings/{found.Id:D}/suggestions";
        string candidate = $"{feed}/{lost.Id:D}";
        using HttpResponseMessage search = await client.GetAsync(feed);
        using HttpResponseMessage updates = await client.GetAsync($"{feed}/updates");
        using HttpResponseMessage thumbnail = await client.GetAsync($"{candidate}/thumbnail?photoId={lost.Photo!.Id:D}&photoRevision={lost.Photo.Revision}");
        using HttpResponseMessage dismissal = await client.PutAsJsonAsync($"{candidate}/dismissal", new DismissSuggestionRequest(
            found.Photo!.Id, found.Photo.Revision, lost.Photo.Id, lost.Photo.Revision));

        Assert.Equal(HttpStatusCode.NotFound, search.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, updates.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, thumbnail.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, dismissal.StatusCode);
        Assert.Empty(await db.Set<SuggestionDismissal>().ToListAsync());
    }

    [Fact]
    public async Task UpdateVersionIsOwnerOnlyAndHasASeparateBudgetFromSearch()
    {
        using var factory = new ListingsApiFactory(seed: false);
        await using ListingsDbContext db = factory.CreateDbContext();
        Listing source = Add(db, ListingType.Lost, Category.Create("bag"));
        await db.SaveChangesAsync();
        int updateRequests = 0;
        using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(builder => builder
            .ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RateLimiting:Policies:listing-suggestion-updates:Capacity"] = "1",
                ["RateLimiting:Policies:listing-suggestion-updates:RefillInterval"] = "00:10:00"
            }))
            .ConfigureTestServices(services => services.AddHttpClient<IMatchingVisualReader, MatchingVisualReader>()
                .ConfigurePrimaryHttpMessageHandler(() => new Ranker(request =>
                {
                    Uri uri = request.RequestUri!;
                    Assert.Equal(factory.PhotoReadKey, Assert.Single(request.Headers.GetValues("X-Listings-Photo-Key")));
                    if (uri.AbsolutePath.EndsWith("suggestion-updates", StringComparison.Ordinal))
                    {
                        updateRequests++;
                        Assert.Equal($"/internal/matching/listings/{source.Id:D}/suggestion-updates", uri.AbsolutePath);
                        Assert.Equal($"?revision={source.Revision}", uri.Query);
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new SuggestionUpdatesDto("23")) };
                    }

                    Assert.EndsWith("visual-suggestions", uri.AbsolutePath, StringComparison.Ordinal);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new VisualSuggestionsResponse(VisualSuggestionStatus.Ready, source.Id, source.Revision,
                            source.Photo!.Id, source.Photo.Revision, [], null))
                    };
                }))));
        using HttpClient client = host.CreateClient();
        string feed = $"/api/listings/{source.Id:D}/suggestions";
        string updates = $"{feed}/updates";
        using HttpResponseMessage anonymous = await client.GetAsync(updates);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        SignIn(client, factory, Guid.NewGuid());
        using HttpResponseMessage foreign = await client.GetAsync(updates);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(0, updateRequests);

        SignIn(client, factory, source.AuthorId);
        SuggestionUpdatesDto? version = await client.GetFromJsonAsync<SuggestionUpdatesDto>(updates);
        Assert.Equal("23", version?.Version);
        using HttpResponseMessage overBudget = await client.GetAsync(updates);
        Assert.Equal(HttpStatusCode.TooManyRequests, overBudget.StatusCode);
        Assert.Equal(1, updateRequests);
        Assert.Equal(SuggestionFeedState.CaughtUp, (await client.GetFromJsonAsync<SuggestionFeedDto>(feed))!.Status);
    }

    [Fact]
    public async Task UpdateVersionRechecksSourceAfterMatchingAndMapsUpstreamFailures()
    {
        using var factory = new ListingsApiFactory(seed: false);
        await using ListingsDbContext db = factory.CreateDbContext();
        Listing source = Add(db, ListingType.Lost, Category.Create("bag"));
        await db.SaveChangesAsync();
        HttpStatusCode upstream = HttpStatusCode.Conflict;
        string version = "invalid";
        Action? duringRead = null;
        using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddHttpClient<IMatchingVisualReader, MatchingVisualReader>().ConfigurePrimaryHttpMessageHandler(() =>
                new Ranker(_ =>
                {
                    duringRead?.Invoke();
                    return new HttpResponseMessage(upstream) { Content = JsonContent.Create(new SuggestionUpdatesDto(version)) };
                }))));
        using HttpClient client = host.CreateClient();
        SignIn(client, factory, source.AuthorId);
        string updates = $"/api/listings/{source.Id:D}/suggestions/updates";

        using HttpResponseMessage conflict = await client.GetAsync(updates);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        upstream = HttpStatusCode.ServiceUnavailable;
        using HttpResponseMessage unavailable = await client.GetAsync(updates);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        upstream = HttpStatusCode.OK;
        using HttpResponseMessage malformed = await client.GetAsync(updates);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, malformed.StatusCode);

        version = "9";
        duringRead = () =>
        {
            source.UpdateDetails(source.AuthorId, source.Revision, "Edited bag", source.Description, source.Location,
                source.OccurredOn, DateTime.UtcNow);
            db.SaveChanges();
        };
        using HttpResponseMessage changed = await client.GetAsync(updates);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        duringRead = () =>
        {
            source.Withdraw(source.AuthorId, source.Revision);
            db.SaveChanges();
        };
        using HttpResponseMessage closed = await client.GetAsync(updates);
        Assert.Equal(HttpStatusCode.NotFound, closed.StatusCode);
    }

    private static void SignIn(HttpClient client, ListingsApiFactory factory, Guid owner)
    {
        var jwt = new JwtSecurityToken("AuthService", "AuthService", [new Claim("sub", owner.ToString())],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.SigningKey)), SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
    }

    private static Listing Add(ListingsDbContext db, ListingType type, Category category, DateOnly? occurredOn = null)
    {
        var listing = Listing.CreateDraft(Guid.NewGuid(), type);
        DateTime now = DateTime.UtcNow;
        listing.UpdateDetails(listing.AuthorId, listing.Revision, "Bag", "Blue bag", "Campus", occurredOn ?? DateOnly.FromDateTime(now), now);
        listing.AddCategory(listing.AuthorId, listing.Revision, category);
        using var bitmap = new SKBitmap(16, 8);
        bitmap.Erase(SKColors.Blue);
        using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Png, 90);
        var photo = Photo.Create("private/" + Guid.NewGuid(), "image/png", encoded.Size);
        listing.ReplacePhoto(listing.AuthorId, listing.Revision, photo);
        listing.Publish(listing.AuthorId, listing.Revision, now);
        new DraftPhotoStore(db).Add(listing, encoded.ToArray());
        return listing;
    }

    private sealed class Ranker(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(respond(request));
        }
    }
}
