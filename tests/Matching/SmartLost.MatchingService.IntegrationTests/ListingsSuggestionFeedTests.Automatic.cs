using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Infrastructure.Persistence;
using SmartLost.MatchingService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    [Theory]
    [InlineData(ListingType.Lost, ListingType.Found, false)]
    [InlineData(ListingType.Found, ListingType.Lost, true)]
    public async Task ANewSearchableListingProducesOnePairAndUpdatesOnlyTheLostOwner(
        ListingType firstType, ListingType secondType, bool cachedBeforeProjection)
    {
        await using var system = new SuggestionHosts(textFirst: true);
        await system.StartAsync();
        await using ListingsDbContext listings = system.ListingsDb();
        var category = Category.Create("backpack");
        var lostDate = DateOnly.FromDateTime(_now);
        DateOnly foundDate = lostDate.AddDays(-30);
        Listing first = Add(listings, firstType, category, "First report", occurredOn: firstType == ListingType.Lost ? lostDate : foundDate);
        Listing second = Add(listings, secondType, category, "Second report", occurredOn: secondType == ListingType.Lost ? lostDate : foundDate);
        Listing tooEarly = Add(listings, ListingType.Found, category, "Found too early", occurredOn: lostDate.AddDays(-31));
        await listings.SaveChangesAsync();

        await system.ProjectAsync(tooEarly, [1f, 0f]);
        await system.ProjectAsync(first, [1f, 0f]);
        if (cachedBeforeProjection)
        {
            await system.EmbedAsync(second, [0f, 1f]);
        }
        else
        {
            await system.ProjectAsync(second, null);
        }

        while (await system.RunAutomaticSuggestionsAsync())
        {
        }

        Listing lost = firstType == ListingType.Lost ? first : second;
        Listing found = firstType == ListingType.Found ? first : second;
        using HttpClient lostOwner = system.Client(lost.AuthorId);
        using HttpClient foundOwner = system.Client(found.AuthorId);
        Assert.Equal("0", await ReadSuggestionVersionAsync(lostOwner, lost.Id));
        Assert.Equal("0", await system.ReadInternalSuggestionVersionAsync(found));

        if (cachedBeforeProjection)
        {
            await system.ProjectAsync(second, null);
        }
        else
        {
            await system.EmbedAsync(second, [0f, 1f]);
        }

        Assert.True(await system.RunAutomaticSuggestionsAsync());
        Assert.False(await system.RunAutomaticSuggestionsAsync());
        string lostVersion = await ReadSuggestionVersionAsync(lostOwner, lost.Id);
        Assert.NotEqual("0", lostVersion);
        Assert.Equal(lostVersion, await system.ReadInternalSuggestionVersionAsync(lost));

        await using MatchingDbContext matching = system.MatchingDb();
        double score = await matching.Database.SqlQuery<double>($"""
            SELECT "Score" AS "Value" FROM "AutomaticSuggestionPairs"
            WHERE "LostId" = {lost.Id}
            """).SingleAsync();
        Assert.Equal(0.35d, score, precision: 12);
        SuggestedListingDto suggestion = Assert.Single((await ReadAsync(lostOwner, lost.Id)).Items);
        Assert.Equal(found.Id, suggestion.ListingId);
        Assert.Equal(score, suggestion.MatchScore!.Value, precision: 12);
        using HttpResponseMessage foundFeed = await foundOwner.GetAsync(Feed(found.Id));
        using HttpResponseMessage foundUpdates = await foundOwner.GetAsync(Feed(found.Id) + "/updates");
        Assert.Equal(HttpStatusCode.NotFound, foundFeed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foundUpdates.StatusCode);

        // Simulate a version retained from before suggestions became exclusive to Lost owners.
        await matching.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "AutomaticSuggestionVersions" ("ListingId", "Version") VALUES ({found.Id}, 17)
            """);
        Assert.Equal("0", await system.ReadInternalSuggestionVersionAsync(found));

        await matching.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "ImageEmbeddings" SET "Vector" = "Vector" WHERE "ListingId" = {second.Id}
            """);
        Assert.True(await system.RunAutomaticSuggestionsAsync());
        Assert.Equal(lostVersion, await ReadSuggestionVersionAsync(lostOwner, lost.Id));
        Assert.Equal("0", await system.ReadInternalSuggestionVersionAsync(found));
    }

    private static async Task<string> ReadSuggestionVersionAsync(HttpClient client, Guid listingId)
    {
        return (await client.GetFromJsonAsync<SuggestionUpdatesDto>(Feed(listingId) + "/updates"))!.Version;
    }
}
