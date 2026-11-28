using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Infrastructure.Persistence;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Infrastructure.Analysis;
using SmartLost.MatchingService.Infrastructure.Focus;
using SmartLost.MatchingService.Infrastructure.Persistence;
using SmartLost.MatchingService.Infrastructure.Persistence.Repositories;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    private static readonly string[] _neutralLabels = ["Stale", "Failed", "Ambiguous", "Broad", "Cropped", "Uncertain"];

    [Theory]
    [InlineData(ListingType.Lost, ListingType.Found)]
    [InlineData(ListingType.Found, ListingType.Lost)]
    public async Task LabelEvidenceReordersAClosestPairAcrossTheOwnerPageBoundary(ListingType sourceType, ListingType candidateType)
    {
        const double Bonus = 0.04;
        var metrics = new SearchCommandTiming();
        await using var system = new SuggestionHosts(metrics: metrics, labelBonus: Bonus);
        await system.StartAsync();
        await using ListingsDbContext listings = system.ListingsDb();
        var category = Category.Create("bag");
        Listing source = Add(listings, sourceType, category, "Source");
        Listing[] leaders = [.. Enumerable.Range(0, 9).Select(i => Add(listings, candidateType, category, $"Leader {i}"))];
        Listing visual = Add(listings, candidateType, category, "Raw boundary");
        Listing near = Add(listings, candidateType, category, "Text boundary");
        Listing far = Add(listings, candidateType, category, "Beyond cap");
        Listing unmarked = Add(listings, candidateType, category, "Without marking");
        Listing marking = Add(listings, candidateType, category, "Marking");
        Listing[] neutral = [.. _neutralLabels.Select(title => Add(listings, candidateType, category, title))];
        Listing[] trailing = [.. Enumerable.Range(0, 4).Select(i => Add(listings, candidateType, category, $"Tail {i}"))];
        await listings.SaveChangesAsync();

        foreach (Listing listing in leaders.Append(source))
        {
            await system.ProjectAsync(listing, [1f, 0f]);
        }
        foreach (Listing listing in neutral)
        {
            await system.ProjectAsync(listing, UnitVector(0.51f));
        }
        foreach (Listing listing in trailing)
        {
            await system.ProjectAsync(listing, [0f, 1f]);
        }
        await system.ProjectAsync(visual, UnitVector(0.5f));
        await system.ProjectAsync(near, UnitVector(0.54f));
        await system.ProjectAsync(far, UnitVector(0.75f));
        await system.ProjectAsync(unmarked, UnitVector(0.57f));
        await system.ProjectAsync(marking, UnitVector(0.59f));

        var text = new DetectedObject("bag", "backpack", ["yellow"], null, null, null, ["Lab   42", "Lab   42", ""], ["tulip print"], []);
        DetectedObject other = text with
        {
            VisibleText = ["  lab 42 "]
        };
        DetectedObject broad = text with
        {
            VisibleText = [],
            DistinctiveFeatures = ["yellow backpack"]
        };
        await using MatchingDbContext matching = system.MatchingDb();
        matching.AddRange(Analysis(source, [text]), Analysis(near, [other]), Analysis(far, [other]),
            Analysis(marking, [text with
            {
                VisibleText = []
            }]), Analysis(neutral[0], [other], revision: 2),
            Analysis(neutral[1], [other], state: "Failed"), Analysis(neutral[2], [other, text]), Analysis(neutral[3], [broad]),
            Analysis(neutral[4], [other]), Analysis(neutral[5], [other], uncertain: true));
        var crop = new PhotoFocusSelection
        {
            ListingId = neutral[4].Id,
            PhotoId = neutral[4].Photo!.Id,
            PhotoRevision = neutral[4].Photo!.Revision,
            ActiveCropId = Guid.NewGuid()
        };
        matching.Add(crop);
        await matching.SaveChangesAsync();

        string json = await matching.Set<PhotoAnalysisWork>().Where(row => row.ListingId == source.Id).Select(row => row.SuggestionsJson!)
            .SingleAsync();
        using var stored = JsonDocument.Parse(json);
        Assert.Equal("Lab   42", stored.RootElement.GetProperty("objects")[0].GetProperty("visibleText")[0].GetString());
        Assert.Equal("tulip print", stored.RootElement.GetProperty("objects")[0].GetProperty("distinctiveFeatures")[0].GetString());
        Assert.Empty(stored.RootElement.GetProperty("uncertainties").EnumerateArray());

        var baseline = new VisualSuggestionSearch(matching, new MatchingOptions());
        VisualSearchPage unassisted = await baseline.SearchAsync(source.Id, source.Revision, 20, null, CancellationToken.None);
        Assert.Equal(visual.Id, unassisted.Hits[9].ListingId);

        var assisted = new VisualSuggestionSearch(matching, new MatchingOptions
        {
            VisualLabelMaximumBonus = Bonus
        });
        VisualSearchPage ranked = await assisted.SearchAsync(source.Id, source.Revision, 20, null, CancellationToken.None);
        Assert.Equal(near.Id, ranked.Hits[9].ListingId);

        using HttpClient owner = system.Client(source.AuthorId);
        metrics.Commands.Clear();
        long started = Stopwatch.GetTimestamp();
        SuggestionFeedDto first = await ReadAsync(owner, source.Id);
        ReportCommands($"label-assisted {sourceType}", started, metrics);
        Assert.Single(metrics.Commands, command => command.Matching);
        Assert.Equal(2, metrics.Commands.Count(command => !command.Matching));
        Assert.Equal(10, first.Items.Count);
        Assert.Equal(near.Id, first.Items[^1].ListingId);
        Assert.Equal(1 - unassisted.Hits.Single(hit => hit.ListingId == near.Id).Distance, first.Items[^1].Similarity);
        Assert.NotNull(first.NextCursor);
        Assert.True(VisualSearchCursor.TryDecode(first.NextCursor, out VisualSearchCursor? cursor));
        Assert.Equal(Bonus, cursor!.LabelMaximumBonus);

        SuggestionFeedDto second = await ReadAsync(owner, source.Id, first.NextCursor);
        Guid[] tail = [visual.Id, .. neutral.Select(item => item.Id).Order(), marking.Id, unmarked.Id, far.Id,
            .. trailing.Select(item => item.Id).Order()];
        Assert.Equal(tail.Take(10), second.Items.Select(item => item.ListingId));
        Assert.NotNull(second.NextCursor);
        SuggestionFeedDto third = await ReadAsync(owner, source.Id, second.NextCursor);
        Assert.Equal(tail.Skip(10), third.Items.Select(item => item.ListingId));
        Assert.Null(third.NextCursor);

        await DismissPageAsync(owner, source.Id, first with
        {
            Items = [first.Items[0]]
        });
        SuggestionFeedDto afterDismissal = await ReadAsync(owner, source.Id);
        Assert.Equal(visual.Id, afterDismissal.Items[^1].ListingId);
        Assert.NotNull(afterDismissal.NextCursor);
        SuggestionFeedDto afterBoundary = await ReadAsync(owner, source.Id, afterDismissal.NextCursor);
        Assert.Equal(tail.Skip(1).Take(10), afterBoundary.Items.Select(item => item.ListingId));
        Assert.NotNull(afterBoundary.NextCursor);
        SuggestionFeedDto afterTail = await ReadAsync(owner, source.Id, afterBoundary.NextCursor);
        Assert.Equal(tail.Skip(11), afterTail.Items.Select(item => item.ListingId));
        Assert.Null(afterTail.NextCursor);
        await DismissPageAsync(owner, source.Id, first, start: 1);
        await DismissPageAsync(owner, source.Id, second with
        {
            Items = [second.Items[0]]
        });
        metrics.Commands.Clear();
        SuggestionFeedDto refill = await ReadAsync(owner, source.Id);
        Assert.Equal(2, metrics.Commands.Count(command => command.Matching));
        Assert.Equal(tail.Skip(1).Take(10), refill.Items.Select(item => item.ListingId));
        Assert.NotNull(refill.NextCursor);
        SuggestionFeedDto refillTail = await ReadAsync(owner, source.Id, refill.NextCursor);
        Assert.Equal(tail.Skip(11), refillTail.Items.Select(item => item.ListingId));
        Assert.Null(refillTail.NextCursor);

        await matching.Set<PhotoAnalysisWork>().Where(row => row.ListingId == source.Id).ExecuteDeleteAsync();
        VisualSearchPage withoutEvidence = await assisted.SearchAsync(source.Id, source.Revision, 20, null, CancellationToken.None);
        Assert.Equal(unassisted.Hits, withoutEvidence.Hits);
        Assert.Equal((0, 0, 0), (system.Models.DinoCalls, system.Models.LocalizationCalls, system.Models.LabelCalls));
    }

    private static float[] UnitVector(float rise)
    {
        float length = MathF.Sqrt(1 + (rise * rise));
        return [1 / length, rise / length];
    }

    private static PhotoAnalysisWork Analysis(Listing listing, DetectedObject[] labels, int? revision = null,
        string state = "Ready", bool uncertain = false)
    {
        return new PhotoAnalysisWork
        {
            Id = Guid.NewGuid(),
            ListingId = listing.Id,
            PhotoId = listing.Photo!.Id,
            PhotoRevision = revision ?? listing.Photo.Revision,
            State = state,
            Kind = DraftAnalysisKind.Traits,
            ModelVersion = "qwen3-vl-4b-instruct:image-labels-v1",
            AvailableAt = DateTime.UnixEpoch,
            SuggestionsJson = JsonSerializer.Serialize(new PhotoAnalysis(labels, uncertain ? ["object unclear"] : []), JsonSerializerOptions.Web)
        };
    }
}
