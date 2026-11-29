using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    [Theory]
    [InlineData(30, 0)]
    [InlineData(29, 1)]
    [InlineData(28, 2)]
    public async Task BudgetCountsRealMatchingWindowsAndContinuesEvenFromAnEmptyOrPartialPage(int dismissed, int visible)
    {
        var metrics = new SearchCommandTiming();
        await using var system = new SuggestionHosts(metrics: metrics, textFirst: true);
        await system.StartAsync();
        await SeedSearchBenchmarkAsync(system, 36);
        Guid source = BenchId(0, 1);
        using HttpClient owner = system.Client(BenchId(0, 3));

        SuggestionFeedDto original = await ReadAsync(owner, source);
        Guid[] expected = [.. (await WalkOwnerItemsAsync(owner, source, original)).Select(item => item.ListingId)];
        Assert.Equal(Enumerable.Range(1, 36).Select(index => BenchId(index, 1)), expected);
        await SeedLeadingDismissalsAsync(system, dismissed);

        var windows = new List<int>();
        metrics.Commands.Clear();
        metrics.NextMatchingCommand = ObserveWindow;
        SuggestionFeedDto first = await ReadAsync(owner, source);
        metrics.NextMatchingCommand = null;
        Assert.Equal([10, 20], windows);
        Assert.Equal(2, metrics.Commands.Count(command => command.Matching));
        Assert.Equal(3, metrics.Commands.Count(command => !command.Matching));
        Assert.Equal(SuggestionFeedState.Ready, first.Status);
        Assert.Equal(visible, first.Items.Count);
        Assert.Equal(visible > 0, first.HasUnreviewed);
        Assert.True(first.HasMoreCandidates);
        Assert.NotNull(first.NextCursor);

        SuggestionFeedDto resumed = await ReadAsync(owner, source, first.NextCursor);
        Assert.Equal(BenchId(31, 1), resumed.Items[0].ListingId);
        Guid[] actual = [.. first.Items.Select(item => item.ListingId),
            .. (await WalkOwnerItemsAsync(owner, source, resumed)).Select(item => item.ListingId)];
        Assert.Equal(expected.Skip(dismissed), actual);
        Assert.Equal((0, 0, 0), (system.Models.DinoCalls, system.Models.LocalizationCalls, system.Models.LabelCalls));

        void ObserveWindow(DbCommand command)
        {
            windows.Add((int)command.Parameters["window_size"].Value!);
            metrics.NextMatchingCommand = ObserveWindow;
        }
    }

    private static async Task SeedLeadingDismissalsAsync(SuggestionHosts system, int dismissed)
    {
        await using ListingsDbContext listings = system.ListingsDb();
        await listings.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SuggestionDismissals" ("OwnerId", "SourceListingId", "CandidateListingId", "SourcePhotoId",
                "CandidatePhotoId", "SourcePhotoRevision", "CandidatePhotoRevision")
            SELECT {BenchId(0, 3)}, {BenchId(0, 1)}, l."Id", {BenchId(0, 2)}, p."Id", 1, 1
            FROM "Listings" l JOIN "Photos" p ON p."ListingId" = l."Id"
            WHERE l."Id" > {BenchId(0, 1)} AND l."Id" <= {BenchId(dismissed, 1)}
            """);
    }
}
