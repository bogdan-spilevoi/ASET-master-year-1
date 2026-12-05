using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.Entities;
using SmartLost.MatchingService.Domain.ValueObjects;
using SmartLost.MatchingService.Infrastructure.Persistence;
using SmartLost.MatchingService.Tests.Support;
using Testcontainers.PostgreSql;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed class VisualSuggestionTests(VisualSuggestionTests.MatchingHost host) : IClassFixture<VisualSuggestionTests.MatchingHost>
{
    private static readonly DateOnly _date = new(2026, 11, 20);
    private static readonly JsonSerializerOptions _json = new(JsonSerializerOptions.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Theory]
    [InlineData(ListingType.Lost)]
    [InlineData(ListingType.Found)]
    public async Task BothDirectionsUseTheActualLostAndFoundDates(ListingType sourceType)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();
        MatchingDbContext db = scope.ServiceProvider.GetRequiredService<MatchingDbContext>();
        await ClearAsync(db);
        ListingType candidateType = sourceType == ListingType.Lost ? ListingType.Found : ListingType.Lost;
        int direction = sourceType == ListingType.Lost ? -1 : 1;
        SearchListing source = Add(db, sourceType, _date, [1f, 0f]);
        SearchListing boundary = Add(db, candidateType, _date.AddDays(30 * direction), [1f, 0f]);
        SearchListing laterFound = Add(db, candidateType, _date.AddDays(-31 * direction), [0f, 1f]);
        Add(db, candidateType, _date.AddDays(31 * direction), [1f, 0f]);
        Add(db, sourceType, _date, [1f, 0f]);
        await db.SaveChangesAsync();

        using HttpClient client = AuthenticatedClient();
        VisualSuggestionsResponse result = await ReadAsync(client, source);
        Assert.Equal(VisualSuggestionStatus.Ready, result.Status);
        Assert.Equal([boundary.Id, laterFound.Id], result.Suggestions.Select(item => item.ListingId));
    }

    [Theory]
    [InlineData(ListingType.Lost, ListingType.Found)]
    [InlineData(ListingType.Found, ListingType.Lost)]
    public async Task IncludesClosestAcrossCategoriesAndPaginatesFullPrecisionTies(ListingType direction, ListingType opposite)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();
        MatchingDbContext db = scope.ServiceProvider.GetRequiredService<MatchingDbContext>();
        await ClearAsync(db);
        SearchListing source = Add(db, direction, _date, [1f, 0f]);
        SearchListing closest = Add(db, opposite, _date, [1f, 0f], id: Id(8), category: "wallet");
        SearchListing firstTie = Add(db, opposite, _date, [1f, 0.004f], id: Id(1), category: "keys");
        SearchListing secondTie = Add(db, opposite, _date, [1f, 0.004f], id: Id(2), category: "keys");
        SearchListing categoryMatch = Add(db, opposite, _date, [MathF.Cos(0.12f), MathF.Sin(0.12f)], id: Id(9));
        SearchListing nearby = Add(db, opposite, _date, [MathF.Cos(0.10f), MathF.Sin(0.10f)], category: "wallet");
        SearchListing negative = Add(db, opposite, _date, [-1f, 0f], id: Id(3));
        SearchListing pending = Add(db, opposite, _date, null);
        Add(db, opposite, _date, [1f, 0f], author: source.AuthorId);
        Add(db, opposite, _date, [1f, 0f], eligible: false);
        Add(db, opposite, _date, [1f, 0f], version: new("other-model", MatchingOptions.Dinov3Version.PreprocessingVersion));
        Add(db, opposite, _date, [1f, 0f], version: new(MatchingOptions.Dinov3Version.ModelVersion, "other-preprocessing"));
        Add(db, opposite, _date, [1f, 0f, 0f]);
        db.Add(ImageEmbedding.Create(pending.Id, new PhotoReference(pending.CurrentPhotoId!.Value, 1), MatchingOptions.Dinov3Version, [1f, 0f]));
        db.Add(ImageEmbedding.Create(source.Id, new PhotoReference(source.CurrentPhotoId!.Value, 1), MatchingOptions.Dinov3Version, [-1f, 0f]));
        await db.SaveChangesAsync();

        using HttpClient client = AuthenticatedClient();
        VisualSuggestionsResponse first = await ReadAsync(client, source, pageSize: 2);
        Assert.Equal((source.Id, source.SourceRevision, source.CurrentPhotoId, source.CurrentPhotoRevision),
            (first.ListingId, first.SourceRevision, first.SourcePhotoId, first.SourcePhotoRevision));
        Assert.Equal([closest.Id, firstTie.Id], first.Suggestions.Select(item => item.ListingId));
        Assert.Equal((closest.SourceRevision, closest.CurrentPhotoId, closest.CurrentPhotoRevision, 1d),
            (first.Suggestions[0].ListingRevision, first.Suggestions[0].PhotoId, first.Suggestions[0].PhotoRevision, first.Suggestions[0].Similarity));
        Assert.True(first.Suggestions[1].Similarity < first.Suggestions[0].Similarity);
        Assert.Equal(Math.Round(first.Suggestions[0].Similarity, 4), Math.Round(first.Suggestions[1].Similarity, 4));
        Assert.NotNull(first.NextCursor);

        VisualSuggestionsResponse second = await ReadAsync(client, source, pageSize: 2, cursor: first.NextCursor);
        Assert.Equal([secondTie.Id, categoryMatch.Id], second.Suggestions.Select(item => item.ListingId));
        Assert.Equal(first.Suggestions[1].Similarity, second.Suggestions[0].Similarity);
        Assert.NotNull(second.NextCursor);
        VisualSuggestionsResponse third = await ReadAsync(client, source, pageSize: 2, cursor: second.NextCursor);
        Assert.Equal([nearby.Id, negative.Id], third.Suggestions.Select(item => item.ListingId));
        Assert.True(third.Suggestions[0].Similarity > second.Suggestions[1].Similarity);
        Assert.Equal(-1d, third.Suggestions[1].Similarity);
        Assert.Null(third.NextCursor);

        db.Add(ImageEmbedding.Create(pending.Id, pending.CurrentPhoto!, MatchingOptions.Dinov3Version, [0f, 1f]));
        await db.SaveChangesAsync();
        VisualSuggestionsResponse fresh = await ReadAsync(client, source);
        Assert.Equal([closest.Id, firstTie.Id, secondTie.Id, categoryMatch.Id, nearby.Id, pending.Id, negative.Id],
            fresh.Suggestions.Select(item => item.ListingId));

        using HttpResponseMessage wrongSource = await client.GetAsync(Route(closest, cursor: first.NextCursor));
        Assert.Equal(HttpStatusCode.Conflict, wrongSource.StatusCode);
        using HttpResponseMessage invalid = await client.GetAsync(Route(source, cursor: "garbage"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task InternalRouteRequiresTheServiceKeyAndReturnsDistinctEmptyStatuses()
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();
        MatchingDbContext db = scope.ServiceProvider.GetRequiredService<MatchingDbContext>();
        await ClearAsync(db);
        SearchListing ready = Add(db, ListingType.Lost, _date, [1f, 0f]);
        SearchListing pending = Add(db, ListingType.Lost, _date, null);
        SearchListing unavailable = Add(db, ListingType.Lost, _date, [1f, 0f], eligible: false);
        SearchListing noPhoto = Add(db, ListingType.Lost, _date, null, hasPhoto: false);
        await db.SaveChangesAsync();
        SearchListing missing = Add(db, ListingType.Lost, _date, null);

        using HttpClient anonymous = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using HttpResponseMessage unauthorized = await anonymous.GetAsync(Route(ready));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        anonymous.DefaultRequestHeaders.Add("X-Listings-Photo-Key", "wrong-key");
        using HttpResponseMessage wrongKey = await anonymous.GetAsync(Route(ready));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKey.StatusCode);
        using HttpResponseMessage hybrid = await anonymous.PostAsJsonAsync("/api/matching/suggestions",
            new
            {
                ListingId = ready.Id,
                ExpectedSourceRevision = ready.SourceRevision
            });
        Assert.Equal(HttpStatusCode.NotFound, hybrid.StatusCode);

        using HttpClient client = AuthenticatedClient();
        (SearchListing Listing, VisualSuggestionStatus Status)[] cases =
        [
            (ready, VisualSuggestionStatus.Ready), (pending, VisualSuggestionStatus.Pending), (missing, VisualSuggestionStatus.Pending),
            (unavailable, VisualSuggestionStatus.Unavailable), (noPhoto, VisualSuggestionStatus.Unavailable)
        ];
        foreach ((SearchListing listing, VisualSuggestionStatus status) in cases)
        {
            VisualSuggestionsResponse result = await ReadAsync(client, listing);
            Assert.Equal(status, result.Status);
            Assert.Empty(result.Suggestions);
            Assert.Null(result.NextCursor);
        }
    }

    private HttpClient AuthenticatedClient()
    {
        HttpClient client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Add("X-Listings-Photo-Key", "test-only-visual-key");
        return client;
    }

    private static async Task<VisualSuggestionsResponse> ReadAsync(HttpClient client, SearchListing listing, int pageSize = 20, string? cursor = null)
    {
        using HttpResponseMessage response = await client.GetAsync(Route(listing, pageSize, cursor));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<VisualSuggestionsResponse>(_json))!;
    }

    private static string Route(SearchListing listing, int pageSize = 20, string? cursor = null)
    {
        string continuation = cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor);
        return $"/internal/matching/listings/{listing.Id:D}/visual-suggestions?expectedSourceRevision={listing.SourceRevision}&pageSize={pageSize}{continuation}";
    }

    private static Guid Id(int value)
    {
        return new Guid(value, 0, 0, new byte[8]);
    }

    private static async Task ClearAsync(MatchingDbContext db)
    {
        await db.ImageEmbeddings.ExecuteDeleteAsync();
        await db.SearchListings.ExecuteDeleteAsync();
    }

    private static SearchListing Add(MatchingDbContext db, ListingType type, DateOnly date, float[]? vector, Guid? id = null,
        string category = "bag", Guid? author = null, bool eligible = true, EmbeddingVersion? version = null, bool hasPhoto = true)
    {
        PhotoReference? photo = hasPhoto ? new PhotoReference(Guid.NewGuid(), 2) : null;
        bool crossCategory = category != "bag";
        var listing = SearchListing.Create(id ?? Guid.NewGuid(), 3, 4, type, author ?? Guid.NewGuid(), photo, [category],
            crossCategory ? "red" : "blue", crossCategory ? ["zipper"] : ["handle"], date,
            crossCategory ? "Station" : "Library", eligible);
        db.Add(listing);
        if (vector is not null)
        {
            db.Add(ImageEmbedding.Create(listing.Id, photo!, version ?? MatchingOptions.Dinov3Version, vector));
        }
        return listing;
    }

    public sealed class MatchingHost : WebApplicationFactory<Program>, IAsyncLifetime
    {
        private readonly PostgreSqlContainer _database = new PostgreSqlBuilder(MatchingPostgreSqlImages.Current)
            .WithDatabase("matching_visual_tests").WithUsername("matching_tests").WithPassword("test-only-database-password").Build();

        public async Task InitializeAsync()
        {
            await _database.StartAsync();
            await using AsyncServiceScope scope = Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<MatchingDbContext>().Database.MigrateAsync();
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:MatchingDatabase"] = _database.GetConnectionString(),
                ["ListingsPhotos:ApiKey"] = "test-only-visual-key",
                ["AiRuntime:BaseUrl"] = "",
                ["Matching:UseTextFirstSuggestions"] = "false"
            }));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.ConfigureTestServices(services => services.AddSimulatedInference());
        }

        Task IAsyncLifetime.DisposeAsync()
        {
            return DisposeAsync().AsTask();
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            await _database.DisposeAsync();
        }
    }
}
