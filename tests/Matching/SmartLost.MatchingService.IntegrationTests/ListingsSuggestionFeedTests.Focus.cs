using System.Net;
using System.Net.Http.Json;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Api.Contracts;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Infrastructure.Persistence;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Exceptions;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Services;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    [Fact]
    public async Task AConfirmedCropReranksTheWholePoolAndFencesOlderWorkWithoutCallingModelsDuringPaging()
    {
        await using var system = new SuggestionHosts();
        await system.StartAsync();
        await using ListingsDbContext db = system.ListingsDb();
        var category = Category.Create("bag");
        Listing source = Add(db, ListingType.Lost, category, "Focus source");
        Listing[] originals = [.. Enumerable.Range(1, 12).Select(i => Add(db, ListingType.Found, category, "Original " + i))];
        Listing promoted = Add(db, ListingType.Found, category, "Promoted");
        await db.SaveChangesAsync();
        await system.ProjectAsync(source, [1f, 0f]);
        foreach (Listing candidate in originals)
        {
            await system.ProjectAsync(candidate, [1f, 0f]);
        }
        await system.ProjectAsync(promoted, [0f, 1f]);

        using HttpClient owner = system.Client(source.AuthorId);
        SuggestionFeedDto previous = await ReadAsync(owner, source.Id);
        Assert.NotNull(previous.NextCursor);
        Assert.DoesNotContain(previous.Items, item => item.ListingId == promoted.Id);
        using HttpResponseMessage dismissed = await DismissAsync(owner, source.Id, previous, previous.Items[0]);
        Assert.Equal(HttpStatusCode.NoContent, dismissed.StatusCode);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        system.Models.Embed = async (call, token) =>
        {
            if (call == 1)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
                return [1f, 0f];
            }
            if (call == 2)
            {
                throw new AiInferenceException("Test inference failure.");
            }
            return [0f, 1f];
        };

        string route = Focus(source);
        var earlier = new ConfirmFocusRequest(Guid.NewGuid(), new FocusBox(0, 0, 500, 1000), null);
        var newer = new ConfirmFocusRequest(Guid.NewGuid(), new FocusBox(500, 0, 1000, 1000), earlier.OperationId);
        Assert.Equal(earlier.OperationId, (await ConfirmAsync(owner, route, earlier)).SelectedCropId);
        Task<bool> oldWork = system.RunFocusAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
        try
        {
            using HttpResponseMessage staleSubmit = await owner.PutAsJsonAsync(route + "/selection",
                new ConfirmFocusRequest(Guid.NewGuid(), earlier.Box, null));
            Assert.Equal(HttpStatusCode.Conflict, staleSubmit.StatusCode);
            Assert.Equal(newer.OperationId, (await ConfirmAsync(owner, route, newer)).SelectedCropId);
            Assert.True(await system.RunFocusAsync());
            FocusOverview failed = await ReadFocusAsync(owner, route, newer.OperationId);
            Assert.Equal("Failed", failed.Operation!.State);
            Assert.Null(failed.ActiveCropId);
            Assert.DoesNotContain((await ReadAsync(owner, source.Id)).Items, item => item.ListingId == promoted.Id);
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.True(await oldWork.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal("Superseded", (await ReadFocusAsync(owner, route, earlier.OperationId)).Operation!.State);
        Assert.Null((await ReadFocusAsync(owner, route, null)).ActiveCropId);

        FocusOverview retry = await ConfirmAsync(owner, route, newer);
        Assert.Equal("Pending", retry.Operation!.State);
        Assert.True(await system.RunFocusAsync());
        FocusOverview active = await ReadFocusAsync(owner, route, newer.OperationId);
        Assert.Equal(newer.OperationId, active.ActiveCropId);
        Assert.NotNull(active.Operation!.RepresentationId);
        Assert.Equal("Ready", (await ConfirmAsync(owner, route, newer)).Operation!.State);
        Assert.False(await system.RunFocusAsync());

        using HttpResponseMessage oldCursor = await owner.GetAsync(Feed(source.Id) + "?cursor=" + Uri.EscapeDataString(previous.NextCursor));
        Assert.Equal(HttpStatusCode.Conflict, oldCursor.StatusCode);
        SuggestionFeedDto fresh = await ReadAsync(owner, source.Id);
        Assert.Equal(promoted.Id, fresh.Items[0].ListingId);
        Assert.Equal(source.Photo!.Id, fresh.SourcePhoto!.Id);
        Assert.DoesNotContain(fresh.Items, item => item.ListingId == previous.Items[0].ListingId);
        Assert.NotNull(fresh.NextCursor);
        Assert.Equal(12, (await WalkOwnerItemsAsync(owner, source.Id, fresh)).Select(item => item.ListingId).Distinct().Count());
        Assert.Equal((3, 0, 0), (system.Models.DinoCalls, system.Models.LocalizationCalls, system.Models.LabelCalls));

        // Ranking uses the candidate's active crop too, even though its full image
        // would still score first against the source's active crop.
        system.Models.Embed = (_, _) => Task.FromResult<float[]>([0f, -1f]);
        using HttpClient candidateOwner = system.Client(promoted.AuthorId);
        await ConfirmAsync(candidateOwner, Focus(promoted), new ConfirmFocusRequest(Guid.NewGuid(), earlier.Box, null));
        Assert.True(await system.RunFocusAsync());
        SuggestionFeedDto usingBothCrops = await ReadAsync(owner, source.Id);
        Assert.DoesNotContain(usingBothCrops.Items, item => item.ListingId == promoted.Id);
        IReadOnlyList<SuggestedListingDto> both = await WalkOwnerItemsAsync(owner, source.Id, usingBothCrops);
        Assert.Equal(-1d, both.Single(item => item.ListingId == promoted.Id).Similarity);
        Assert.Equal((4, 0, 0), (system.Models.DinoCalls, system.Models.LocalizationCalls, system.Models.LabelCalls));
    }

    [Fact]
    public async Task DraftOwnerCanUseAManualBoxWhenLocalizationIsMalformedOrOffline()
    {
        await using var system = new SuggestionHosts();
        await system.StartAsync();
        await using ListingsDbContext db = system.ListingsDb();
        var category = Category.Create("bag");
        Listing draft = Add(db, ListingType.Found, category, "Unpublished photo", publish: false);
        await db.SaveChangesAsync();
        using HttpClient owner = system.Client(draft.AuthorId);
        using HttpClient stranger = system.Client(Guid.NewGuid());
        string route = Focus(draft);
        using HttpResponseMessage denied = await stranger.GetAsync(route + "/photo");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using HttpResponseMessage preview = await owner.GetAsync(route + "/photo");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal("image/jpeg", preview.Content.Headers.ContentType?.MediaType);

        system.Models.Locate = () => new FocusProposals([new FocusBox(0, 0, 1001, 100)]);
        foreach (string mode in new[] { "malformed", "offline", "valid" })
        {
            if (mode == "offline")
            {
                system.Models.Locate = () => throw new AiInferenceException("Test Qwen offline.");
            }
            if (mode == "valid")
            {
                system.Models.Locate = () => new FocusProposals([new FocusBox(10, 10, 990, 990)]);
            }
            var proposal = new ProposeFocusRequest(Guid.NewGuid(), "blue bag");
            using HttpResponseMessage requested = await owner.PostAsJsonAsync(route + "/proposals", proposal);
            Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
            Assert.True(await system.RunFocusAsync());
            FocusOverview status = await ReadFocusAsync(owner, route, proposal.OperationId);
            Assert.Equal(mode == "valid" ? "Ready" : "Failed", status.Operation!.State);
            Assert.Null(status.SelectedCropId);
            Assert.Null(status.ActiveCropId);
        }
        Assert.Equal(0, system.Models.DinoCalls);
        using HttpResponseMessage invalid = await owner.PutAsJsonAsync(route + "/selection",
            new ConfirmFocusRequest(Guid.NewGuid(), new FocusBox(0, 0, 1001, 100), null));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var manual = new ConfirmFocusRequest(Guid.NewGuid(), new FocusBox(25, 25, 800, 950), null);
        await ConfirmAsync(owner, route, manual);
        Assert.True(await system.RunFocusAsync());
        Assert.Equal(manual.OperationId, (await ReadFocusAsync(owner, route, manual.OperationId)).ActiveCropId);
        Listing opposite = Add(db, ListingType.Lost, category, "Opposite listing");
        await db.SaveChangesAsync();
        await system.ProjectAsync(opposite, [0f, 1f]);
        using HttpResponseMessage published = await owner.PostAsJsonAsync($"/api/listings/drafts/{draft.Id:D}/publish",
            new ListingRevisionRequest(draft.Revision));
        Assert.Equal(HttpStatusCode.NoContent, published.StatusCode);
        await db.Entry(draft).ReloadAsync();
        await system.ProjectAsync(draft, null);
        using HttpClient lostOwner = system.Client(opposite.AuthorId);
        Assert.Equal(draft.Id, Assert.Single((await ReadAsync(lostOwner, opposite.Id)).Items).ListingId);
        Assert.Equal((1, 3, 0), (system.Models.DinoCalls, system.Models.LocalizationCalls, system.Models.LabelCalls));
    }

    private static string Focus(Listing listing)
    {
        return $"/api/listings/{listing.Id:D}/focus/{listing.Photo!.Id:D}/{listing.Photo.Revision}";
    }

    private static async Task<FocusOverview> ReadFocusAsync(HttpClient client, string route, Guid? operationId)
    {
        return (await client.GetFromJsonAsync<FocusOverview>(operationId is Guid id ? route + $"?operationId={id:D}" : route))!;
    }

    private static async Task<FocusOverview> ConfirmAsync(HttpClient owner, string route, ConfirmFocusRequest request)
    {
        using HttpResponseMessage response = await owner.PutAsJsonAsync(route + "/selection", request);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<FocusOverview>())!;
    }

    private sealed class FocusModels : IPhotoLocalizer, IImageEmbeddingGenerator, IPhotoAnalyzer
    {
        private int _dino;
        private int _localization;
        private int _labels;

        public int DinoCalls => Volatile.Read(ref _dino);
        public int LocalizationCalls => Volatile.Read(ref _localization);
        public int LabelCalls => Volatile.Read(ref _labels);

        public Func<int, CancellationToken, Task<float[]>> Embed
        {
            get; set;
        } = (_, _) => Task.FromResult<float[]>([0f, 1f]);

        public Func<PhotoContent, CancellationToken, Task<float[]>>? EmbedPhoto
        {
            get; set;
        }

        public Func<FocusProposals> Locate
        {
            get; set;
        } = () => throw new InvalidOperationException("No localization expected.");

        public async Task<GeneratedEmbedding> GenerateAsync(PhotoContent photo, CancellationToken cancellationToken)
        {
            Assert.Equal("image/jpeg", photo.MediaType);
            int count = Interlocked.Increment(ref _dino);
            float[] vector = EmbedPhoto is null ? await Embed(count, cancellationToken) : await EmbedPhoto(photo, cancellationToken);
            return new GeneratedEmbedding(MatchingOptions.Dinov3Version, vector);
        }

        public Task<FocusProposals> LocateAsync(PhotoContent photo, string hint, CancellationToken token)
        {
            Assert.Equal("blue bag", hint);
            Interlocked.Increment(ref _localization);
            return Task.FromResult(Locate());
        }

        public Func<PhotoAnalysis> Analyze
        {
            get; set;
        } = () => throw new InvalidOperationException("Labels are independent from localization and ranking.");

        public Task<PhotoAnalysis> AnalyzeAsync(PhotoContent photo, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _labels);
            return Task.FromResult(Analyze());
        }
    }
}
