using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Infrastructure.Persistence;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Exceptions;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.Entities;
using SmartLost.MatchingService.Infrastructure.Analysis;
using SmartLost.MatchingService.Infrastructure.Persistence;
using SmartLost.MatchingService.Infrastructure.Persistence.Repositories;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    [Theory]
    [InlineData(ListingType.Lost, ListingType.Found)]
    [InlineData(ListingType.Found, ListingType.Lost)]
    public async Task CanonicalCategoriesFavorNearTiesWithoutHidingMiscategorizedMatches(ListingType direction, ListingType opposite)
    {
        await using var system = new SuggestionHosts();
        await system.StartAsync();
        await using ListingsDbContext listings = system.ListingsDb();
        await using MatchingDbContext matching = system.MatchingDb();
        var broad = Category.Create("drinkware");
        var dog = Category.Create("dog collar");
        var mug = Category.Create("coffee mug");
        var tea = Category.Create("tea set");
        Listing source = Add(listings, direction, broad, "Source");
        Listing candidate = Add(listings, opposite, mug, "Near", publish: false);
        candidate.AddCategory(candidate.AuthorId, candidate.Revision, tea);
        candidate.Publish(candidate.AuthorId, candidate.Revision, _now);
        Listing miscategorized = Add(listings, opposite, dog, "Miscategorized match");
        Listing[] fallbacks = [.. Enumerable.Range(0, 4).Select(index => Add(listings, opposite, broad, $"Fallback {index}"))];
        await listings.SaveChangesAsync();
        await system.ProjectAsync(source, [1f, 0f]);
        await system.ProjectAsync(miscategorized, [1f, 0f]);
        await system.ProjectAsync(candidate, UnitVector(0.405f));
        foreach (Listing fallback in fallbacks)
        {
            await system.ProjectAsync(fallback, UnitVector(0.40f));
        }
        await system.ProjectAsync(source, null); // Repeat delivery shares the same scheduled trait work.

        using HttpClient owner = system.Client(source.AuthorId);
        Guid[] broadOrder = [miscategorized.Id, .. fallbacks.Select(item => item.Id).Order(), candidate.Id];
        Guid[] refinedOrder = [miscategorized.Id, candidate.Id, .. fallbacks.Select(item => item.Id).Order()];
        SuggestionFeedDto broadPage = await ReadAsync(owner, source.Id);
        Assert.Equal(broadOrder, (await WalkOwnerItemsAsync(owner, source.Id, broadPage)).Select(item => item.ListingId));
        Assert.NotNull(broadPage.NextCursor);
        var target = new DraftPhotoTarget(source.Id, source.Photo!.Id, source.Photo.Revision);
        PhotoAnalysisWork work = await matching.Set<PhotoAnalysisWork>().SingleAsync(row => row.ListingId == source.Id);
        Assert.Equal(target.RequestId(DraftAnalysisKind.Traits), work.Id);
        var detected = new DetectedObject("drinkware", "  COFFEE   MUG ", [], null, null, null, [], [], []);
        PhotoAnalysisWork ready = Analysis(source, [detected]);
        work.SuggestionsJson = ready.SuggestionsJson;
        work.ModelVersion = ready.ModelVersion;
        work.State = "Ready";
        await matching.SaveChangesAsync();
        Assert.Equal(refinedOrder, (await WalkOwnerItemsAsync(owner, source.Id, await ReadAsync(owner, source.Id)))
            .Select(item => item.ListingId));
        using HttpResponseMessage stale = await owner.GetAsync(Feed(source.Id) + "?cursor=" + Uri.EscapeDataString(broadPage.NextCursor));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        await matching.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "SearchListings" SET "CategoryKeys" = ARRAY['mug','tea set']::text[] WHERE "Id" = {source.Id}
            """);
        SuggestionFeedDto deduplicated = await ReadAsync(owner, source.Id);
        Assert.Equal(refinedOrder, (await WalkOwnerItemsAsync(owner, source.Id, deduplicated)).Select(item => item.ListingId));
        Assert.Single(await matching.ImageEmbeddings.Where(row => row.ListingId == source.Id).ToListAsync());

        int oldRevision = source.Photo.Revision;
        listings.Entry(source.Photo).Property(photo => photo.Revision).CurrentValue++;
        source.UpdateDetails(source.AuthorId, source.Revision, source.Title, source.Description, source.Location, source.OccurredOn, _now);
        await listings.SaveChangesAsync();
        await system.ProjectAsync(source, [1f, 0f]);
        work.SuggestionsJson = Analysis(source, [detected with
        {
            ObjectType = "invented extraterrestrial"
        }], oldRevision).SuggestionsJson;
        await matching.SaveChangesAsync();
        SearchListing projection = await matching.SearchListings.AsNoTracking().SingleAsync(row => row.Id == source.Id);
        Assert.Equal(["drinkware"], projection.CanonicalCategoryKeys);
        SuggestionFeedDto fresh = await ReadAsync(owner, source.Id);
        Assert.Equal(broadOrder, (await WalkOwnerItemsAsync(owner, source.Id, fresh)).Select(item => item.ListingId));
        Assert.Equal(2, await matching.Set<PhotoAnalysisWork>().CountAsync(row => row.ListingId == source.Id));

        var scheduler = new PublishedTraitsScheduler(matching);
        Assert.Null(await scheduler.BackfillBatchAsync(null, _now, CancellationToken.None));
        Assert.Equal(2, await matching.Set<PhotoAnalysisWork>().CountAsync(row => row.ListingId == source.Id));
        Assert.Equal(0, system.Models.LabelCalls);
    }

    [Fact]
    public async Task OfflinePublishedTraitsLeaveSameCategoryBrowsingAvailable()
    {
        await using var system = new SuggestionHosts();
        await system.StartAsync();
        await using ListingsDbContext listings = system.ListingsDb();
        var category = Category.Create("mug");
        Listing source = Add(listings, ListingType.Lost, category, "Source");
        Listing candidate = Add(listings, ListingType.Found, category, "Candidate");
        await listings.SaveChangesAsync();
        await system.ProjectAsync(source, [1f, 0f]);
        await system.ProjectAsync(candidate, [1f, 0f]);
        system.Models.Analyze = () => throw new AiInferenceException("Qwen offline");
        Assert.True(await system.RunTraitsAsync());

        using HttpClient owner = system.Client(source.AuthorId);
        Assert.Equal(candidate.Id, Assert.Single((await ReadAsync(owner, source.Id)).Items).ListingId);
        Assert.Equal((0, 1), (system.Models.DinoCalls, system.Models.LabelCalls));
        await using MatchingDbContext matching = system.MatchingDb();
        Assert.Single(await matching.Set<PhotoAnalysisWork>().Where(row => row.State == "Failed").ToListAsync());
    }

    [Fact]
    public async Task TraitsFinishingDuringTheFirstProjectionAreNotLost()
    {
        await using var system = new SuggestionHosts();
        await system.StartAsync();
        await using ListingsDbContext listings = system.ListingsDb();
        var broad = Category.Create("drinkware");
        Listing source = Add(listings, ListingType.Lost, broad, "Concurrent publication");
        await listings.SaveChangesAsync();
        await using MatchingDbContext traits = system.MatchingDb();
        var result = new DetectedObject(null, "coffee mug", [], null, null, null, [], [], []);
        PhotoAnalysisWork pending = Analysis(source, [result], state: "Pending");
        traits.Add(pending);
        await traits.SaveChangesAsync();

        await using IDbContextTransaction update = await traits.Database.BeginTransactionAsync();
        pending.State = "Ready";
        await traits.SaveChangesAsync();
        Task projection = system.ProjectAsync(source, null);
        try
        {
            await using MatchingDbContext observer = system.MatchingDb();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!await observer.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS (SELECT 1 FROM pg_locks WHERE locktype = 'advisory' AND NOT granted
                    AND database = (SELECT oid FROM pg_database WHERE datname = current_database())) AS "Value"
                """).SingleAsync(timeout.Token))
            {
                await Task.Delay(25, timeout.Token);
            }
        }
        finally
        {
            await update.CommitAsync();
            await projection;
        }
        Assert.Equal(["mug"], (await traits.SearchListings.AsNoTracking().SingleAsync()).CanonicalCategoryKeys);
        Assert.Single(await traits.Set<PhotoAnalysisWork>().ToListAsync());
    }

    [Theory]
    [InlineData(ListingType.Lost, ListingType.Found)]
    [InlineData(ListingType.Found, ListingType.Lost)]
    public async Task ShortlistMatchesExhaustiveRankingOnEveryPage(ListingType direction, ListingType opposite)
    {
        const double Cap = 0.02;
        await using var system = new SuggestionHosts();
        await system.StartAsync();
        await using ListingsDbContext listings = system.ListingsDb();
        await using MatchingDbContext matching = system.MatchingDb();
        var category = Category.Create("backpack");
        var differentCategory = Category.Create("wallet");
        Listing source = Add(listings, direction, category, "Source");
        Listing[] candidates = [.. Enumerable.Range(0, 36).Select(i => Add(listings, opposite,
            i % 2 == 0 ? category : differentCategory, $"Candidate {i}"))];
        await listings.SaveChangesAsync();
        await system.ProjectAsync(source, [1f, 0f]);
        var text = new DetectedObject(null, null, [], null, null, null, ["Matching fixture 42"], ["floral print"], []);
        matching.Add(Analysis(source, [text]));
        Dictionary<Guid, double> bonuses = [];
        for (int i = 0; i < candidates.Length; i++)
        {
            Listing candidate = candidates[i];
            await system.ProjectAsync(candidate, UnitVector(0.3f + (0.025f * (i / 2))));
            if (i % 3 == 0)
            {
                matching.Add(Analysis(candidate, [text]));
                bonuses[candidate.Id] = Cap;
            }
            else if (i % 3 == 1)
            {
                matching.Add(Analysis(candidate, [text with
                {
                    VisibleText = []
                }]));
                bonuses[candidate.Id] = Cap * 0.5;
            }
        }
        await matching.SaveChangesAsync();
        var baseline = new VisualSuggestionSearch(matching, new MatchingOptions());
        VisualSearchPage raw = await baseline.SearchAsync(source.Id, source.Revision, 100, null, CancellationToken.None);
        Guid[] expected = [.. raw.Hits.OrderBy(hit => hit.RankDistance - bonuses.GetValueOrDefault(hit.ListingId))
            .ThenBy(hit => hit.ListingId).Select(hit => hit.ListingId)];
        var assisted = new VisualSuggestionSearch(matching, new MatchingOptions
        {
            VisualLabelMaximumBonus = Cap
        });
        VisualSearchCursor? cursor = null;
        List<Guid> actual = [];
        for (int index = 0; index < expected.Length; index += 3)
        {
            VisualSearchPage page = await assisted.SearchAsync(source.Id, source.Revision, 3, cursor, CancellationToken.None);
            actual.AddRange(page.Hits.Take(3).Select(hit => hit.ListingId));
            VisualSearchHit last = page.Hits[2];
            cursor = new VisualSearchCursor(page.SourceEmbeddingId!.Value, source.Revision, last.RankDistance, last.ListingId, Cap, page.CategoryStamp);
        }
        Assert.Equal(expected, actual);
        Assert.Empty((await assisted.SearchAsync(source.Id, source.Revision, 3, cursor, CancellationToken.None)).Hits);
    }
}
