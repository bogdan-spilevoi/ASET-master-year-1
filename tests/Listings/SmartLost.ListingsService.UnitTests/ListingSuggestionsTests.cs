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
        Listing source = Add(db, ListingType.Found, category);
        Listing first = Add(db, ListingType.Lost, category);
        Listing next = Add(db, ListingType.Lost, category);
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
        var jwt = new JwtSecurityToken("AuthService", "AuthService", [new Claim("sub", source.AuthorId.ToString())],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.SigningKey)), SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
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

    private static Listing Add(ListingsDbContext db, ListingType type, Category category)
    {
        var listing = Listing.CreateDraft(Guid.NewGuid(), type);
        DateTime now = DateTime.UtcNow;
        listing.UpdateDetails(listing.AuthorId, listing.Revision, "Bag", "Blue bag", "Campus", DateOnly.FromDateTime(now), now);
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
