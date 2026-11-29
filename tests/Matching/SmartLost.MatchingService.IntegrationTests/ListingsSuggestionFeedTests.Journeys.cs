using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Api.Contracts;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Infrastructure.Persistence;
using SmartLost.MatchingService.Application.Exceptions;
using SmartLost.MatchingService.Domain.Enums;
using SmartLost.MatchingService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    [Theory]
    [InlineData(ListingType.Lost, ListingType.Found)]
    [InlineData(ListingType.Found, ListingType.Lost)]
    public async Task BrokerJourneyFindsTheTwentyFirstItemAfterPagingAndDismissals(ListingType sourceType, ListingType candidateType)
    {
        await using var system = new SuggestionHosts(brokered: true);
        await system.StartAsync();
        var images = new JourneyImages(system);
        Guid category = await AddJourneyCategoryAsync(system);
        JourneyPhoto source = await PublishPhotoAsync(system, images, sourceType, category, 1, [1f, 0f]);
        for (int index = 2; index <= 21; index++)
        {
            await PublishPhotoAsync(system, images, candidateType, category, index, [1f, 0f]);
        }
        await system.PublishOutboxAsync(21);
        await WaitForReadyCountAsync(system, 21);

        using HttpClient owner = system.Client(source.OwnerId);
        SuggestionFeedDto first = await ReadAsync(owner, source.Draft.ListingId);
        Assert.Equal(3, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        await AssertThumbnailAsync(owner, first.Items[0]);
        await DismissPageAsync(owner, source.Draft.ListingId, first);
        SuggestionFeedDto second = await ReadAsync(owner, source.Draft.ListingId, first.NextCursor);
        Assert.Equal(3, second.Items.Count);
        var seen = first.Items.Select(item => item.ListingId).ToHashSet();
        for (SuggestionFeedDto page = second; ; page = await ReadAsync(owner, source.Draft.ListingId, page.NextCursor))
        {
            Assert.All(page.Items, item => Assert.True(seen.Add(item.ListingId)));
            await DismissPageAsync(owner, source.Draft.ListingId, page);
            if (page.NextCursor is null)
            {
                break;
            }
        }
        Assert.Equal(20, seen.Count);
        Assert.Equal(SuggestionFeedState.CaughtUp, (await ReadAsync(owner, source.Draft.ListingId)).Status);

        JourneyPhoto newItem = await PublishPhotoAsync(system, images, candidateType, category, 22, [-1f, 0f]);
        await system.PublishOutboxAsync(1);
        await system.WaitForPreparationAsync(newItem.Draft.ListingId, EmbeddingPreparationState.Ready);
        SuggestionFeedDto fresh = await ReadAsync(owner, source.Draft.ListingId);
        Assert.True(fresh.HasUnreviewed);
        Assert.Equal((newItem.Draft.ListingId, -1d), (Assert.Single(fresh.Items).ListingId, fresh.Items[0].Similarity));
        await AssertThumbnailAsync(owner, fresh.Items[0]);
        Assert.Equal((22, 0, 0), (system.Models.DinoCalls, system.Models.LocalizationCalls, system.Models.LabelCalls));
    }

    [Fact]
    public async Task BrokerJourneyReranksABusyPhotoAfterConfirmationAndPreservesDismissals()
    {
        await using var system = new SuggestionHosts(brokered: true);
        await system.StartAsync();
        var images = new JourneyImages(system);
        Guid category = await AddJourneyCategoryAsync(system);
        JourneyPhoto source = await PublishPhotoAsync(system, images, ListingType.Lost, category, 1, [1f, 0f], busy: true);
        // The uncropped vector is a deliberately weak match for every candidate.
        for (int index = 2; index <= 12; index++)
        {
            await PublishPhotoAsync(system, images, ListingType.Found, category, index, [0.1f, MathF.Sqrt(0.99f)]);
        }
        JourneyPhoto promoted = await PublishPhotoAsync(system, images, ListingType.Found, category, 13, [0f, 1f]);
        await system.PublishOutboxAsync(13);
        await WaitForReadyCountAsync(system, 13);

        using HttpClient owner = system.Client(source.OwnerId);
        SuggestionFeedDto before = await ReadAsync(owner, source.Draft.ListingId);
        Assert.NotNull(before.NextCursor);
        Assert.All(before.Items, item => Assert.InRange(item.Similarity, 0d, 0.101d));
        Assert.DoesNotContain(before.Items, item => item.ListingId == promoted.Draft.ListingId);
        await AssertThumbnailAsync(owner, before.Items[0]);
        using HttpResponseMessage dismiss = await DismissAsync(owner, source.Draft.ListingId, before, before.Items[0]);
        Assert.Equal(HttpStatusCode.NoContent, dismiss.StatusCode);

        string focus = FocusPath(source.Draft);
        var selection = new ConfirmFocusRequest(Guid.NewGuid(), new FocusBox(350, 200, 750, 800), null);
        await ConfirmAsync(owner, focus, selection);
        await WaitForFocusAsync(owner, focus, selection.OperationId, "Ready");
        using HttpResponseMessage obsolete = await owner.GetAsync(Feed(source.Draft.ListingId) + "?cursor=" + Uri.EscapeDataString(before.NextCursor));
        Assert.Equal(HttpStatusCode.Conflict, obsolete.StatusCode);
        SuggestionFeedDto after = await ReadAsync(owner, source.Draft.ListingId);
        Assert.Equal(promoted.Draft.ListingId, after.Items[0].ListingId);
        Assert.Equal(1d, after.Items[0].Similarity);
        Assert.DoesNotContain(after.Items, item => item.ListingId == before.Items[0].ListingId);
        await AssertThumbnailAsync(owner, after.Items[0]);
        await ReadAsync(owner, source.Draft.ListingId, after.NextCursor);
        Assert.Equal((14, 0, 0), (system.Models.DinoCalls, system.Models.LocalizationCalls, system.Models.LabelCalls));
    }

    [Fact]
    public async Task BrokerJourneyKeepsManualFocusAndExistingSearchUsableDuringModelOutages()
    {
        await using var system = new SuggestionHosts(brokered: true);
        await system.StartAsync();
        system.Models.Locate = () => throw new AiInferenceException("Qwen offline");
        var images = new JourneyImages(system);
        Guid category = await AddJourneyCategoryAsync(system);
        JourneyPhoto source = await PublishPhotoAsync(system, images, ListingType.Found, category, 1, [1f, 0f]);
        JourneyPhoto ready = await PublishPhotoAsync(system, images, ListingType.Lost, category, 2, [0f, 1f]);
        await system.PublishOutboxAsync(2);
        await WaitForReadyCountAsync(system, 2);
        using HttpClient owner = system.Client(source.OwnerId);
        SuggestionFeedDto ordinary = await ReadAsync(owner, source.Draft.ListingId);
        Assert.Equal(ready.Draft.ListingId, Assert.Single(ordinary.Items).ListingId);
        await AssertThumbnailAsync(owner, ordinary.Items[0]);

        string focus = FocusPath(source.Draft);
        var proposed = new ProposeFocusRequest(Guid.NewGuid(), "blue bag");
        using HttpResponseMessage localization = await owner.PostAsJsonAsync(focus + "/proposals", proposed);
        Assert.Equal(HttpStatusCode.Accepted, localization.StatusCode);
        FocusOverview unavailable = await WaitForFocusAsync(owner, focus, proposed.OperationId, "Failed");
        Assert.Null(unavailable.ActiveCropId);
        var manual = new ConfirmFocusRequest(Guid.NewGuid(), new FocusBox(0, 0, 700, 700), null);
        await ConfirmAsync(owner, focus, manual);
        FocusOverview focused = await WaitForFocusAsync(owner, focus, manual.OperationId, "Ready");
        Assert.Equal(manual.OperationId, focused.ActiveCropId);
        Assert.Equal(1d, Assert.Single((await ReadAsync(owner, source.Draft.ListingId)).Items).Similarity);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        system.Models.EmbedPhoto = async (_, token) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            throw new AiInferenceException("DINOv3 offline");
        };
        // Publishing returns 204 before the blocked inference call can finish.
        JourneyPhoto outage = await PublishPhotoAsync(system, images, ListingType.Lost, category, 3, [0f, 1f]);
        await system.PublishOutboxAsync(1);
        using HttpClient newOwner = system.Client(outage.OwnerId);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(SuggestionFeedState.Pending, (await ReadAsync(newOwner, outage.Draft.ListingId)).Status);
            Assert.Equal(ready.Draft.ListingId, Assert.Single((await ReadAsync(owner, source.Draft.ListingId)).Items).ListingId);
        }
        finally
        {
            release.TrySetResult();
        }

        await system.WaitForPreparationAsync(outage.Draft.ListingId, EmbeddingPreparationState.Failed);
        Assert.Equal(SuggestionFeedState.Failed, (await ReadAsync(newOwner, outage.Draft.ListingId)).Status);
        Assert.Equal(ready.Draft.ListingId, Assert.Single((await ReadAsync(owner, source.Draft.ListingId)).Items).ListingId);
        Assert.Equal((4, 1, 0), (system.Models.DinoCalls, system.Models.LocalizationCalls, system.Models.LabelCalls));
    }

    private static async Task<Guid> AddJourneyCategoryAsync(SuggestionHosts system)
    {
        await using ListingsDbContext db = system.ListingsDb();
        var category = Category.Create("bag");
        db.Add(category);
        await db.SaveChangesAsync();
        return category.Id;
    }

    private static async Task<JourneyPhoto> PublishPhotoAsync(SuggestionHosts system, JourneyImages images, ListingType type,
        Guid category, int marker, float[] vector, bool busy = false, string? categoryName = null,
        string? broadClass = null, string[]? traits = null)
    {
        var owner = Guid.NewGuid();
        using HttpClient client = system.Client(owner);
        byte[] bytes = images.Register(marker, vector, busy);
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(type.ToString()), "type");
        using var photo = new ByteArrayContent(bytes);
        photo.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        multipart.Add(photo, "photo", "item.jpg");
        using HttpResponseMessage uploaded = await client.PostAsync("/api/listings/drafts", multipart);
        Assert.Equal(HttpStatusCode.Created, uploaded.StatusCode);
        DraftCreatedDto draft = (await uploaded.Content.ReadFromJsonAsync<DraftCreatedDto>())!;
        string route = $"/api/listings/drafts/{draft.ListingId:D}";
        using HttpResponseMessage saved = await client.PatchAsJsonAsync(route, new DraftPatchDto(draft.Revision,
            "Item " + marker, "Item from the verification fixture", "Campus", new DateOnly(2026, 11, 20), Traits: traits,
            CategoryIds: categoryName is null ? [category] : null, CategoryName: categoryName, BroadClass: broadClass, Latitude: 46.77, Longitude: 23.59));
        saved.EnsureSuccessStatusCode();
        JsonElement details = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(type.ToString(), details.GetProperty("type").GetString());
        using HttpResponseMessage published = await client.PostAsJsonAsync(route + "/publish",
            new ListingRevisionRequest(details.GetProperty("revision").GetInt32()));
        Assert.Equal(HttpStatusCode.NoContent, published.StatusCode);
        return new JourneyPhoto(owner, draft);
    }

    private static async Task AssertThumbnailAsync(HttpClient client, SuggestedListingDto item)
    {
        using HttpResponseMessage response = await client.GetAsync(item.ThumbnailUrl);
        response.EnsureSuccessStatusCode();
        using var thumbnail = SKBitmap.Decode(await response.Content.ReadAsByteArrayAsync());
        Assert.InRange(thumbnail.Width, 1, 320);
        Assert.InRange(thumbnail.Height, 1, 320);
    }

    private static async Task WaitForReadyCountAsync(SuggestionHosts system, int count)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        await using MatchingDbContext db = system.MatchingDb();
        while (await db.EmbeddingPreparationTasks.CountAsync(row => row.IsPublicationWork &&
                   row.State == EmbeddingPreparationState.Ready, deadline.Token) < count)
        {
            await Task.Delay(50, deadline.Token);
        }
    }

    private static async Task<FocusOverview> WaitForFocusAsync(HttpClient owner, string route, Guid operation, string expected)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            FocusOverview status = (await owner.GetFromJsonAsync<FocusOverview>(route + $"?operationId={operation:D}", deadline.Token))!;
            if (status.Operation?.State == expected)
            {
                return status;
            }
            await Task.Delay(50, deadline.Token);
        }
    }

    private static string FocusPath(DraftCreatedDto draft)
    {
        return $"/api/listings/{draft.ListingId:D}/focus/{draft.PhotoId:D}/{draft.PhotoRevision}";
    }

    private sealed record JourneyPhoto(Guid OwnerId, DraftCreatedDto Draft);

    private sealed class JourneyImages
    {
        private readonly ConcurrentDictionary<string, float[]> _full = new(StringComparer.Ordinal);

        public JourneyImages(SuggestionHosts system)
        {
            system.Models.EmbedPhoto = (photo, _) => Task.FromResult(
                _full.TryGetValue(Convert.ToHexString(SHA256.HashData(photo.Content.Span)), out float[]? vector)
                    ? vector : [0f, 1f]);
        }

        public byte[] Register(int marker, float[] vector, bool busy)
        {
            using var bitmap = new SKBitmap(80, 60);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(new SKColor((byte)(marker * 7), 70, 90));
            using var paint = new SKPaint
            {
                Color = SKColors.Blue
            };
            if (busy)
            {
                for (int stripe = 0; stripe < 80; stripe += 4)
                {
                    canvas.DrawRect(stripe, 0, 2, 60, paint);
                }
            }
            canvas.DrawRect(30, 18, 22, 28, paint);
            using SKData data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
            byte[] bytes = data.ToArray();
            Assert.True(_full.TryAdd(Convert.ToHexString(SHA256.HashData(bytes)), vector));
            return bytes;
        }
    }
}
