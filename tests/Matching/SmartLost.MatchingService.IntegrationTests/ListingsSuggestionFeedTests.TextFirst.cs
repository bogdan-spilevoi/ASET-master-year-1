using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
    [InlineData(ListingType.Lost, ListingType.Found)]
    [InlineData(ListingType.Found, ListingType.Lost)]
    public async Task TextFirstPublishesSelectedTraitsAndReranksAcrossBatchBoundaries(ListingType direction, ListingType opposite)
    {
        await using var system = new SuggestionHosts(brokered: true, textFirst: true);
        await system.StartAsync();
        var images = new JourneyImages(system);
        JourneyPhoto published = await PublishPhotoAsync(system, images, direction, Guid.Empty, 1, [1f, 0f],
            categoryName: "Rucsac montan", broadClass: "Bagaje", traits: ["fermoar roșu", "negru"]);
        await system.PublishOutboxAsync(1);
        await WaitForReadyCountAsync(system, 1);

        using HttpClient owner = system.Client(published.OwnerId);
        Guid source = published.Draft.ListingId;
        JsonElement mine = await owner.GetFromJsonAsync<JsonElement>("/api/listings/mine?state=Open&pageSize=12");
        Assert.Equal(source, Assert.Single(mine.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        using HttpClient other = system.Client(Guid.NewGuid());
        JsonElement otherListings = await other.GetFromJsonAsync<JsonElement>("/api/listings/mine?state=Open&pageSize=12");
        Assert.Empty(otherListings.GetProperty("items").EnumerateArray());
        await using MatchingDbContext matching = system.MatchingDb();
        Assert.Equal(["backpack", "black", "luggage", "montan", "red", "zipper"], await IndexedTermsAsync(matching, source));

        Guid assigned = await AssignedCategoryAsync(system, source);
        Assert.Equal(SuggestionFeedState.CaughtUp, (await ReadAsync(owner, source)).Status);
        var candidates = new JourneyPhoto[12];
        for (int rank = 1; rank <= candidates.Length; rank++)
        {
            candidates[rank - 1] = await PublishPhotoAsync(system, images, opposite, Guid.Empty, rank + 1,
                rank == 8 ? [1f, 0f] : [0f, 1f], categoryName: "Hiking backpack",
                broadClass: "Luggage", traits: ["red zipper", .. Enumerable.Range(1, rank).Select(number => "modifier" + number)]);
        }
        await system.PublishOutboxAsync(candidates.Length);
        await WaitForReadyCountAsync(system, candidates.Length + 1);
        SuggestionFeedDto first = await ReadAsync(owner, source);
        Assert.Equal(candidates[7].Draft.ListingId, first.Items[0].ListingId);
        Assert.Equal(1d, first.Items[0].Similarity);
        Assert.InRange(first.Items[0].MatchScore!.Value, 0.65, 1);
        await AssertThumbnailAsync(owner, first.Items[0]);
        var seen = new List<Guid>();
        for (SuggestionFeedDto page = first; ; page = await ReadAsync(owner, source, page.NextCursor))
        {
            seen.AddRange(page.Items.Select(item => item.ListingId));
            await DismissPageAsync(owner, source, page);
            if (page.NextCursor is null)
            {
                break;
            }
        }
        Assert.Equal([candidates[7].Draft.ListingId, .. candidates.Where((_, index) => index != 7).Select(photo => photo.Draft.ListingId)], seen);
        Assert.Equal(SuggestionFeedState.CaughtUp, (await ReadAsync(owner, source)).Status);


        JourneyPhoto newcomer = await PublishPhotoAsync(system, images, opposite, assigned, 14, [1f, 0f], traits: ["rank 20"]);
        await system.PublishOutboxAsync(1);
        await WaitForReadyCountAsync(system, candidates.Length + 2);
        using HttpResponseMessage expired = await owner.GetAsync(Feed(source) + "?cursor=" + Uri.EscapeDataString(first.NextCursor!));
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        Assert.Equal(newcomer.Draft.ListingId, Assert.Single((await ReadAsync(owner, source)).Items).ListingId);

        using HttpResponseMessage edit = await owner.PutAsJsonAsync($"/api/listings/{source:D}",
            new EditOpenListingDto(first.SourceRevision, "Edited", "Same photo", new DateOnly(2026, 11, 20),
                [assigned], ["fermoar verde"]));
        Assert.Equal(HttpStatusCode.NoContent, edit.StatusCode);
        await system.PublishOutboxAsync(1);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!await matching.SearchListings.AnyAsync(row => row.Id == source && row.SourceRevision > first.SourceRevision, deadline.Token))
        {
            await Task.Delay(50, deadline.Token);
        }
        Assert.Equal(["backpack", "green", "luggage", "montan", "zipper"], await IndexedTermsAsync(matching, source));
        Assert.Equal(candidates.Length + 2, system.Models.DinoCalls);
        Assert.Equal(newcomer.Draft.ListingId, Assert.Single((await ReadAsync(owner, source)).Items).ListingId);
    }

    [Fact]
    public async Task CosineUsesFullSparseNormsAndPreservesRareMarkings()
    {
        await using var system = new SuggestionHosts(textFirst: true);
        await system.StartAsync();
        await using ListingsDbContext listings = system.ListingsDb();
        Listing source = Add(listings, ListingType.Lost, Category.Create("Rucsác HZX-99"), "Source");
        Listing repeated = Add(listings, ListingType.Found, Category.Create("backpack hzx-99 HZX"), "Repeated marking");
        Listing partial = Add(listings, ListingType.Found, Category.Create("backpack noisy"), "Extra unrelated term");
        Listing disjoint = Add(listings, ListingType.Found, Category.Create("marmota"), "No overlapping term");
        await listings.SaveChangesAsync();
        foreach (Listing listing in new[] { source, repeated, partial, disjoint })
        {
            await system.ProjectAsync(listing, [1f, 0f]);
        }

        await system.ProjectAsync(source, null);

        using HttpClient owner = system.Client(source.AuthorId);
        SuggestionFeedDto feed = await ReadAsync(owner, source.Id);
        Assert.Equal([repeated.Id, partial.Id], feed.Items.Select(hit => hit.ListingId));

        double common = 1 + Math.Log(5d / 4);
        double marking = 1 + Math.Log(5d / 3);
        double noise = 1 + Math.Log(5d / 2);
        double repeat = 1 + Math.Log(2d);
        double sourceSquared = (common * common) + (2 * marking * marking);
        double repeatedSquared = (common * common) + (marking * marking) + (repeat * marking * repeat * marking);
        double repeatedDot = (common * common) + (marking * marking) + (repeat * marking * marking);
        double expectedRepeat = 0.65 + (0.35 * repeatedDot / Math.Sqrt(sourceSquared * repeatedSquared));
        double expectedPartial = 0.65 + (0.35 * common * common / Math.Sqrt(sourceSquared * ((common * common) + (noise * noise))));
        Assert.Equal(expectedRepeat, feed.Items[0].MatchScore!.Value, precision: 12);
        Assert.Equal(expectedPartial, feed.Items[1].MatchScore!.Value, precision: 12);
    }

    [Fact]
    public async Task LexicalBackfillResumesInBoundedBatchesAndCountsEachDocument()
    {
        await using var system = new SuggestionHosts(textFirst: true);
        await system.StartAsync();
        await using MatchingDbContext matching = system.MatchingDb();
        await matching.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "SearchListings" DISABLE TRIGGER search_listing_mark_lexical;
            ALTER TABLE "SearchListings" DISABLE TRIGGER search_listing_refresh_lexical;
            INSERT INTO "SearchListings" ("Id", "SourceRevision", "ChangeSequence", "Type", "AuthorId",
                "CurrentPhotoId", "CurrentPhotoRevision", "CategoryKeys", "Traits", "OccurredOn", "Location", "Eligible")
            SELECT gen_random_uuid(), 1, 1, 'Lost', gen_random_uuid(), gen_random_uuid(), 1,
                ARRAY['rucsac'], ARRAY['negru'], DATE '2026-11-20', 'Campus', true FROM generate_series(1, 105);
            ALTER TABLE "SearchListings" ENABLE TRIGGER search_listing_mark_lexical;
            ALTER TABLE "SearchListings" ENABLE TRIGGER search_listing_refresh_lexical;
            """);
        Assert.Equal(100, await system.BackfillTextAsync());
        Assert.Equal(5, await system.BackfillTextAsync());
        Assert.Equal(0, await system.BackfillTextAsync());
        int count = await matching.Database.SqlQueryRaw<int>(
            """SELECT "DocumentCount"::integer AS "Value" FROM "LexicalDocumentFrequency" WHERE "Term" = 'backpack'""").SingleAsync();
        Assert.Equal(105, count);

        await matching.Database.ExecuteSqlRawAsync("""
            UPDATE "SearchListings" SET "Eligible" = false WHERE "Id" IN (SELECT "Id" FROM "SearchListings" ORDER BY "Id" LIMIT 5)
            """);
        Assert.Equal(100, await matching.Database.SqlQueryRaw<int>(
            """SELECT "DocumentCount"::integer AS "Value" FROM "LexicalCorpus" """).SingleAsync());
        Assert.Equal(100, await matching.Database.SqlQueryRaw<int>(
            """SELECT "DocumentCount"::integer AS "Value" FROM "LexicalDocumentFrequency" WHERE "Term" = 'black'""").SingleAsync());
    }

    private static async Task<string[]> IndexedTermsAsync(MatchingDbContext db, Guid id)
    {
        return [.. await db.Database.SqlQuery<string>($"""
            SELECT "Term" AS "Value" FROM "LexicalPostings" WHERE "ListingId" = {id} ORDER BY "Term"
            """).ToListAsync()];
    }

    private static async Task<Guid> AssignedCategoryAsync(SuggestionHosts system, Guid source)
    {
        await using ListingsDbContext listings = system.ListingsDb();
        return await listings.Listings.Where(listing => listing.Id == source).SelectMany(listing => listing.Categories)
            .Where(row => row.Category.NormalizedName == "rucsac montan" && row.Category.BroadClass == "bagaje")
            .Select(row => row.CategoryId).SingleAsync();
    }
}
