using System.Net;
using Microsoft.EntityFrameworkCore;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Infrastructure.Outbox;
using SmartLost.ListingsService.Infrastructure.Persistence;
using SmartLost.MatchingService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    [Fact]
    public async Task CategoryRenameAndClassChangesRefreshPublishedListingsByStableId()
    {
        await using var system = new SuggestionHosts(brokered: true, textFirst: true);
        await system.StartAsync();
        var images = new JourneyImages(system);
        await using ListingsDbContext listings = system.ListingsDb();
        var sourceCategory = Category.Create("Umbrelă");
        var renamed = Category.Create("Qzx");
        var untouched = Category.Create("Qzx other");
        listings.Categories.AddRange(sourceCategory, renamed, untouched);
        await listings.SaveChangesAsync();

        JourneyPhoto source = await PublishPhotoAsync(system, images, ListingType.Lost, sourceCategory.Id, 1, [1f, 0f]);
        JourneyPhoto candidate1 = await PublishPhotoAsync(system, images, ListingType.Found, renamed.Id, 2, [1f, 0f]);
        JourneyPhoto candidate2 = await PublishPhotoAsync(system, images, ListingType.Found, renamed.Id, 3, [0f, 1f]);
        JourneyPhoto unrelated = await PublishPhotoAsync(system, images, ListingType.Found, untouched.Id, 4, [1f, 0f]);
        await system.PublishOutboxAsync(4);
        await WaitForReadyCountAsync(system, 4);
        using HttpClient owner = system.Client(source.OwnerId);
        SuggestionFeedDto empty = await ReadAsync(owner, source.Draft.ListingId);
        Assert.Equal(SuggestionFeedState.CaughtUp, empty.Status);
        Assert.Empty(empty.Items);
        await using MatchingDbContext matching = system.MatchingDb();
        Dictionary<Guid, int> originalRevisions = await matching.SearchListings.AsNoTracking()
            .ToDictionaryAsync(row => row.Id, row => row.SourceRevision);

        string stale = FormattableString.Invariant($"?cursor=text1:{Guid.NewGuid():N}:1:old");
        using HttpResponseMessage oldCursor = await owner.GetAsync(Feed(source.Draft.ListingId) + stale);
        Assert.Equal(HttpStatusCode.Conflict, oldCursor.StatusCode);

        renamed.Rename("Umbrella");
        await listings.SaveChangesAsync();
        await RefreshAndPublishAsync(system);

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Guid[] relatedIds = [candidate1.Draft.ListingId, candidate2.Draft.ListingId];
        while (await matching.SearchListings.AsNoTracking().CountAsync(row => relatedIds.Contains(row.Id) && row.ChangeSequence == 2, deadline.Token) < 2)
        {
            await Task.Delay(50, deadline.Token);
        }
        Assert.Equal(relatedIds, (await ReadAsync(owner, source.Draft.ListingId)).Items.Select(item => item.ListingId));
        Assert.Equal(1, (await matching.SearchListings.SingleAsync(row => row.Id == unrelated.Draft.ListingId, deadline.Token)).ChangeSequence);

        renamed.Rename("Qzx");
        renamed.ChangeBroadClass("UMBRÉLLA");
        await listings.SaveChangesAsync();
        await RefreshAndPublishAsync(system);
        while (await matching.SearchListings.AsNoTracking().CountAsync(row => relatedIds.Contains(row.Id) && row.ChangeSequence == 3, deadline.Token) < 2)
        {
            await Task.Delay(50, deadline.Token);
        }
        Assert.Equal(relatedIds, (await ReadAsync(owner, source.Draft.ListingId)).Items.Select(item => item.ListingId));
        Assert.Equal(4, system.Models.DinoCalls);
        Assert.Equal(4, await matching.ImageEmbeddings.CountAsync(deadline.Token));
        Assert.All(await matching.SearchListings.AsNoTracking().ToListAsync(deadline.Token), row => Assert.Equal(originalRevisions[row.Id], row.SourceRevision));
    }

    private static async Task RefreshAndPublishAsync(SuggestionHosts system)
    {
        for (int index = 0; index < 3; index++)
        {
            // Each batch uses a new scope. The third retires the cursor after the exact-size final batch.
            await using ListingsDbContext db = system.ListingsDb();
            var processor = new CatalogSnapshotRefresh(db, new ListingSnapshotBackfill(db, TimeProvider.System));
            Assert.True(await processor.ProcessBatchAsync(1, CancellationToken.None));
        }
        await using ListingsDbContext empty = system.ListingsDb();
        Assert.False(await new CatalogSnapshotRefresh(empty, new ListingSnapshotBackfill(empty, TimeProvider.System))
            .ProcessBatchAsync(1, CancellationToken.None));
        await system.PublishOutboxAsync(2);
    }
}
