using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Api.Contracts;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Monitoring;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Enums;
using SmartLost.ListingsService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.ListingsService.UnitTests;

public sealed class ListingLifecycleTests
{
    private static readonly string[] _traits = ["zip"];

    [Fact]
    public async Task CategorySelectionRemainsPrivateUntilPublicationAndReusesTheCatalog()
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        using ListingsDbContext db = factory.CreateDbContext();
        var owner = Guid.NewGuid();
        SignIn(client, factory, owner);
        Assert.Empty((await client.GetFromJsonAsync<CategoryDto[]>("/api/categories"))!);
        Guid? categoryId = null;
        foreach (string name in new[] { "  Studio   Headphones ", "studio headphones" })
        {
            var listing = Listing.CreateDraft(owner, ListingType.Found);
            db.Add(listing);
            await db.SaveChangesAsync();
            string route = $"/api/listings/drafts/{listing.Id}";
            using HttpResponseMessage patch = await client.PatchAsJsonAsync(route, new
            {
                expectedRevision = 1,
                categoryName = name,
                broadClass = " Electronics "
            });
            patch.EnsureSuccessStatusCode();
            JsonElement saved = await client.GetFromJsonAsync<JsonElement>(route);
            int savedRevision = saved.GetProperty("revision").GetInt32();
            Assert.Equal("studio headphones", saved.GetProperty("draftCategoryName").GetString());
            Assert.Equal("electronics", saved.GetProperty("draftBroadClass").GetString());
            Assert.Equal(0, saved.GetProperty("categories").GetArrayLength());
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(route + "/publish", new ListingRevisionRequest(savedRevision))).StatusCode);
            Assert.Equal(categoryId.HasValue ? 1 : 0, await db.Categories.CountAsync());
            using HttpResponseMessage partialPin = await client.PatchAsJsonAsync(route, new
            {
                expectedRevision = savedRevision,
                latitude = 44
            });
            Assert.Equal(HttpStatusCode.BadRequest, partialPin.StatusCode);
            using HttpResponseMessage details = await client.PatchAsJsonAsync(route, new
            {
                expectedRevision = savedRevision,
                title = "Found",
                description = "Wireless",
                latitude = 44.435,
                longitude = 26.05,
                occurredOn = "2025-01-01"
            });
            details.EnsureSuccessStatusCode();
            JsonElement pinned = await details.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(44.435, pinned.GetProperty("latitude").GetDouble());
            Assert.Equal(26.05, pinned.GetProperty("longitude").GetDouble());
            int revision = pinned.GetProperty("revision").GetInt32();
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(route + "/publish", new ListingRevisionRequest(revision))).StatusCode);
            JsonElement publicDetails = await client.GetFromJsonAsync<JsonElement>($"/api/listings/{listing.Id}");
            Assert.Equal(44.435, publicDetails.GetProperty("latitude").GetDouble());
            JsonElement nearby = await client.GetFromJsonAsync<JsonElement>("/api/listings?latitude=44.435&longitude=26.051&radiusMeters=100");
            Assert.Contains(nearby.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == listing.Id);
            JsonElement outside = await client.GetFromJsonAsync<JsonElement>("/api/listings?latitude=44.435&longitude=26.051&radiusMeters=20");
            Assert.Equal(0, outside.GetProperty("totalCount").GetInt32());
            CategoryDto category = Assert.Single((await client.GetFromJsonAsync<CategoryDto[]>("/api/categories"))!);
            Assert.Equal("electronics", category.BroadClass);
            categoryId ??= category.Id;
            Assert.Equal(categoryId, category.Id);
        }
        Assert.Equal(2, await db.ListingCategories.CountAsync(a => a.CategoryId == categoryId));
    }

    [Fact]
    public async Task OnlyOwnerCanReadDraftPhotoAndDeleteDraftWithItsPayload()
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        using ListingsDbContext db = factory.CreateDbContext();
        var owner = Guid.NewGuid();
        var draft = Listing.CreateDraft(owner, ListingType.Found);
        byte[] bytes = [1, 2, 3];
        draft.ReplacePhoto(owner, draft.Revision, Photo.Create("private/test", "image/png", bytes.Length));
        new DraftPhotoStore(db).Add(draft, bytes);
        Listing published = Open(ListingType.Found, Category.Create("Books"), owner);
        db.Add(published);
        await db.SaveChangesAsync();

        string path = $"/api/listings/drafts/{draft.Id}";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path + "/photo")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync(path)).StatusCode);
        SignIn(client, factory, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path + "/photo")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(path)).StatusCode);

        SignIn(client, factory, owner);
        using HttpResponseMessage photo = await client.GetAsync(path + "/photo");
        photo.EnsureSuccessStatusCode();
        Assert.Equal("image/png", photo.Content.Headers.ContentType!.MediaType);
        Assert.Equal(bytes, await photo.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path + "/photo")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(path)).StatusCode);
        Assert.False(await db.Set<PhotoPayload>().AnyAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/listings/drafts/{published.Id}")).StatusCode);
        Assert.True(await db.Listings.AnyAsync(l => l.Id == published.Id));
    }

    [Fact]
    public async Task PrivatePartialEditsPreserveOmissionsAndPublishWithoutAi()
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        JsonElement api = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        JsonElement suggestions = api.GetProperty("paths").GetProperty("/api/listings/{id}/suggestions").GetProperty("get");
        Assert.True(suggestions.GetProperty("responses").TryGetProperty("200", out _));
        Assert.True(suggestions.GetProperty("security")[0].TryGetProperty("Bearer", out _));
        var owner = Guid.NewGuid();
        var draft = Listing.CreateDraft(owner, ListingType.Lost);
        draft.ReplacePhoto(owner, draft.Revision, Photo.Create("private/photo", "image/png", 12));
        var category = Category.Create("Bags");
        using ListingsDbContext db = factory.CreateDbContext();
        db.AddRange(draft, category);
        await db.SaveChangesAsync();
        string path = $"/api/listings/drafts/{draft.Id}";
        SignIn(client, factory, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync(path, new
        {
            expectedRevision = 2,
            title = "Other"
        })).StatusCode);
        SignIn(client, factory, owner);
        JsonElement snapshot = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("occurredOn").ValueKind);
        Assert.Equal(draft.Photo!.Id, snapshot.GetProperty("photo").GetProperty("id").GetGuid());
        int rev = snapshot.GetProperty("revision").GetInt32();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path + "/publish", new
        {
            expectedRevision = rev
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync(path, new
        {
            expectedRevision = rev
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync(path, new
        {
            expectedRevision = rev,
            categoryIds = new[] { Guid.NewGuid() }
        })).StatusCode);
        using HttpResponseMessage first = await client.PatchAsJsonAsync(path, new
        {
            expectedRevision = rev,
            title = "Backpack",
            colour = "blue",
            traits = _traits,
            categoryIds = new[] { category.Id }
        });
        first.EnsureSuccessStatusCode();
        int next = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetInt32();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PatchAsJsonAsync(path, new
        {
            expectedRevision = rev,
            title = "stale"
        })).StatusCode);
        using HttpResponseMessage second = await client.PatchAsJsonAsync(path, new
        {
            expectedRevision = next,
            description = "Canvas",
            latitude = 44.435,
            longitude = 26.05,
            location = "Campus",
            occurredOn = "2025-01-01",
            colour = "",
            traits = Array.Empty<string>(),
            categoryIds = Array.Empty<Guid>()
        });
        second.EnsureSuccessStatusCode();
        snapshot = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Backpack", snapshot.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("colour").ValueKind);
        Assert.Equal(0, snapshot.GetProperty("traits").GetArrayLength());
        next = snapshot.GetProperty("revision").GetInt32();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path + "/publish", new
        {
            expectedRevision = next
        })).StatusCode);
        using HttpResponseMessage final = await client.PatchAsJsonAsync(path, new
        {
            expectedRevision = next,
            categoryIds = new[] { category.Id }
        });
        final.EnsureSuccessStatusCode();
        next = (await final.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetInt32();
        var verdicts = new ConcurrentQueue<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Name == "smartlost.publication.checks")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) => verdicts.Enqueue((string)tags[0].Value!));
        listener.Start();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path + "/publish", new
        {
            expectedRevision = next - 1
        })).StatusCode);
        Assert.Empty(await db.OutboxMessages.ToListAsync());
        Assert.Equal("validated", Assert.Single(verdicts));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(path + "/publish", new
        {
            expectedRevision = next
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/listings/{draft.Id}")).StatusCode);
        Assert.Single(await db.OutboxMessages.ToListAsync());
        Assert.Equal(["validated", "validated"], verdicts);
    }

    [Fact]
    public void StaleCommitTriggersAViolationAndRecordsTheTimestampForTheAlert()
    {
        var verdicts = new List<string>();
        var violations = new List<long>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == "SmartLost.Listings.Publication")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            if (instrument.Name == "smartlost.publication.checks")
            {
                verdicts.Add((string)tags[0].Value!);
            }
            else
            {
                violations.Add(value);
            }
        });
        listener.Start();

        TimeProvider clock = TimeProvider.System;
        var monitor = new PublicationMonitor(NullLogger<PublicationMonitor>.Instance, clock);
        var listingId = Guid.NewGuid();
        monitor.Observe(listingId, 1, 2, committed: false, rejectedForRevision: false);
        monitor.Observe(listingId, 2, 2, committed: false, rejectedForRevision: true);
        Assert.Empty(verdicts);

        long start = clock.GetUtcNow().ToUnixTimeSeconds();
        monitor.Observe(listingId, 1, 2, committed: true, rejectedForRevision: false);
        Assert.Equal("violation", Assert.Single(verdicts));
        Assert.InRange(Assert.Single(violations), start, clock.GetUtcNow().ToUnixTimeSeconds());
    }

    [Fact]
    public async Task FinderResponseIsRequiredBeforeRecoveryAndCreditsExactlyOneAward()
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        using ListingsDbContext db = factory.CreateDbContext();
        var category = Category.Create("Keys");
        Listing lost = Open(ListingType.Lost, category);
        Listing other = Open(ListingType.Lost, category);
        Listing found = Open(ListingType.Found, category);
        Listing rejected = Open(ListingType.Found, category);
        Listing backup = Open(ListingType.Found, category);
        db.AddRange(lost, other, found, rejected, backup);
        await db.SaveChangesAsync();
        Task<HttpResponseMessage> Decide(Listing source, Listing candidate, string choice, int? revision = null) =>
            client.PostAsJsonAsync($"/api/listings/{source.Id}/match-decisions", new
            {
                foundListingId = candidate.Id,
                lostRevision = source.Revision,
                foundRevision = revision ?? candidate.Revision,
                choice
            });

        SignIn(client, factory, lost.AuthorId);
        SuggestionFeedDto feed = (await client.GetFromJsonAsync<SuggestionFeedDto>($"/api/listings/{lost.Id}/suggestions"))!;
        Assert.Equal(SuggestionFeedState.Unavailable, feed.Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Decide(lost, other, "Accept")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Decide(other, found, "Accept")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Decide(lost, found, "Accept", 100)).StatusCode);
        using HttpResponseMessage rejection = await Decide(lost, rejected, "Reject");
        Assert.Equal("Rejected", (await rejection.Content.ReadFromJsonAsync<DecisionDto>())!.State);
        Assert.Equal(HttpStatusCode.Conflict, (await Decide(lost, rejected, "Accept")).StatusCode);
        using HttpResponseMessage requested = await Decide(lost, found, "Request");
        requested.EnsureSuccessStatusCode();
        DecisionDto reservation = (await requested.Content.ReadFromJsonAsync<DecisionDto>())!;
        Assert.Equal("Requested", reservation.State);
        string decision = $"/api/match-decisions/{reservation.DecisionId}";
        using HttpResponseMessage replay = await Decide(lost, found, "Request");
        Assert.Equal(reservation, await replay.Content.ReadFromJsonAsync<DecisionDto>());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(decision + "/confirm-recovery", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(decision + "/approve", null)).StatusCode);
        Assert.Equal(MatchingAvailability.Available, (await db.Listings.AsNoTracking().SingleAsync(l => l.Id == found.Id)).MatchingAvailability);

        SignIn(client, factory, other.AuthorId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/listings/{found.Id}/match-decisions")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(decision + "/reject", null)).StatusCode);
        using HttpResponseMessage otherRequest = await Decide(other, found, "Request");
        DecisionDto competing = (await otherRequest.Content.ReadFromJsonAsync<DecisionDto>())!;

        SignIn(client, factory, found.AuthorId);
        ListingMatchDecisionDto[] incoming = (await client.GetFromJsonAsync<ListingMatchDecisionDto[]>($"/api/listings/{found.Id}/match-decisions"))!;
        Assert.Equal(2, incoming.Length);
        Assert.Contains(incoming, item => item.DecisionId == reservation.DecisionId && item.OtherListingId == lost.Id && item.State == "Requested");
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(decision + "/confirm-recovery", null)).StatusCode);
        using HttpResponseMessage approved = await client.PostAsync(decision + "/approve", null);
        Assert.Equal("Accepted", (await approved.Content.ReadFromJsonAsync<DecisionDto>())!.State);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(decision + "/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/match-decisions/{competing.DecisionId}/approve", null)).StatusCode);

        SignIn(client, factory, lost.AuthorId);
        using HttpResponseMessage requestAfterApproval = await Decide(lost, found, "Request");
        Assert.Equal("Accepted", (await requestAfterApproval.Content.ReadFromJsonAsync<DecisionDto>())!.State);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync(decision + "/cancel-acceptance", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(decision + "/confirm-recovery", null)).StatusCode);
        using HttpResponseMessage fresh = await Decide(lost, found, "Request");
        DecisionDto newRequest = (await fresh.Content.ReadFromJsonAsync<DecisionDto>())!;
        Assert.NotEqual(reservation.DecisionId, newRequest.DecisionId);
        decision = $"/api/match-decisions/{newRequest.DecisionId}";

        using HttpResponseMessage backupRequest = await Decide(lost, backup, "Request");
        DecisionDto pendingBackup = (await backupRequest.Content.ReadFromJsonAsync<DecisionDto>())!;
        SignIn(client, factory, found.AuthorId);
        using HttpResponseMessage declined = await client.PostAsync($"/api/match-decisions/{competing.DecisionId}/reject", null);
        Assert.Equal("Rejected", (await declined.Content.ReadFromJsonAsync<DecisionDto>())!.State);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(decision + "/approve", null)).StatusCode);
        SignIn(client, factory, lost.AuthorId);

        using HttpResponseMessage confirm = await client.PostAsync(decision + "/confirm-recovery", null);
        confirm.EnsureSuccessStatusCode();
        RecoveryDto? recovery = await confirm.Content.ReadFromJsonAsync<RecoveryDto>();
        using HttpResponseMessage repeated = await client.PostAsync(decision + "/confirm-recovery", null);
        Assert.Equal(recovery, await repeated.Content.ReadFromJsonAsync<RecoveryDto>());
        SignIn(client, factory, other.AuthorId);
        Assert.Equal(HttpStatusCode.Conflict, (await Decide(other, found, "Request")).StatusCode);
        SignIn(client, factory, backup.AuthorId);
        ListingMatchDecisionDto[] closed = (await client.GetFromJsonAsync<ListingMatchDecisionDto[]>($"/api/listings/{backup.Id}/match-decisions"))!;
        Assert.Equal("Invalidated", Assert.Single(closed).State);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/match-decisions/{pendingBackup.DecisionId}/approve", null)).StatusCode);
        CredibilityEntry award = Assert.Single(await db.CredibilityEntries.AsNoTracking().ToListAsync());
        Assert.Equal(found.AuthorId, award.BeneficiaryId);
        Assert.Equal(recovery!.RecoveryId, award.RecoveryId);
        Assert.Equal(ListingState.Open, (await db.Listings.AsNoTracking().SingleAsync(l => l.Id == found.Id)).State);
        Assert.Equal(ClosureReason.Recovered, (await db.Listings.AsNoTracking().SingleAsync(l => l.Id == lost.Id)).ClosureReason);
    }

    [Fact]
    public async Task OnlyOwnerCanEditOpenReportAtCurrentRevisionAndChangesInvalidateMatchesOnce()
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        using ListingsDbContext db = factory.CreateDbContext();
        var category = Category.Create("Keys");
        var replacement = Category.Create("Accessories");
        Listing lost = Open(ListingType.Lost, category);
        Listing found = Open(ListingType.Found, category);
        var decision = MatchDecision.CreateSuggested(lost, found);
        decision.Request(lost.AuthorId, DateTime.UtcNow);
        decision.Respond(decision.FoundListing.AuthorId, DateTime.UtcNow, true);
        db.AddRange(decision, replacement);
        await db.SaveChangesAsync();
        string route = $"/api/listings/{found.Id}";
        EditOpenListingDto edit = new(found.Revision, found.Title, found.Description, found.OccurredOn,
            [category.Id], [], Location: found.Location);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(route, edit)).StatusCode);
        SignIn(client, factory, lost.AuthorId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync(route, edit)).StatusCode);
        SignIn(client, factory, found.AuthorId);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(route, edit)).StatusCode);
        Assert.Equal(MatchDecisionState.Accepted, (await db.MatchDecisions.AsNoTracking().SingleAsync()).State);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(route, edit with
        {
            CategoryIds = []
        })).StatusCode);
        edit = edit with
        {
            Title = "Keys on ring",
            CategoryIds = [replacement.Id],
            Traits = ["silver"],
            Latitude = 0,
            Longitude = 2,
            Location = ""
        };
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(route, edit)).StatusCode);
        JsonElement details = await client.GetFromJsonAsync<JsonElement>(route);
        Assert.Equal(edit.Title, details.GetProperty("title").GetString());
        Assert.Equal(replacement.Id, Assert.Single(details.GetProperty("categories").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal("silver", Assert.Single(details.GetProperty("traits").EnumerateArray()).GetString());
        Assert.Equal(0, details.GetProperty("latitude").GetDouble());
        Assert.Equal(edit.ExpectedRevision + 1, details.GetProperty("revision").GetInt32());
        Assert.Equal(MatchDecisionState.Invalidated, (await db.MatchDecisions.AsNoTracking().SingleAsync()).State);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(route, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(route + "/withdraw", new ListingRevisionRequest(edit.ExpectedRevision))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(route + "/withdraw", new ListingRevisionRequest(edit.ExpectedRevision + 1))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync(route, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(route)).StatusCode);
        JsonElement mine = await client.GetFromJsonAsync<JsonElement>("/api/listings/mine?closureReason=Withdrawn");
        Assert.Equal(edit.ExpectedRevision + 1, Assert.Single(mine.GetProperty("items").EnumerateArray()).GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task WithdrawalInvalidatesReservationWithoutAward()
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        using ListingsDbContext db = factory.CreateDbContext();
        var category = Category.Create("Bags");
        Listing lost = Open(ListingType.Lost, category);
        Listing found = Open(ListingType.Found, category);
        var decision = MatchDecision.CreateSuggested(lost, found);
        decision.Request(lost.AuthorId, DateTime.UtcNow);
        decision.Respond(decision.FoundListing.AuthorId, DateTime.UtcNow, true);
        db.Add(decision);
        await db.SaveChangesAsync();
        SignIn(client, factory, found.AuthorId);
        using HttpResponseMessage withdrawal = await client.PostAsJsonAsync($"/api/listings/{found.Id}/withdraw", new
        {
            expectedRevision = found.Revision
        });
        Assert.Equal(HttpStatusCode.NoContent, withdrawal.StatusCode);
        Assert.Equal(MatchDecisionState.Invalidated, (await db.MatchDecisions.AsNoTracking().SingleAsync()).State);
        Assert.Empty(await db.CredibilityEntries.ToListAsync());
    }

    [Fact]
    public async Task MyListingsFiltersAndPaginatesOnlyTheAuthenticatedOwnersReports()
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        using ListingsDbContext db = factory.CreateDbContext();
        const string MinePath = "/api/listings/mine";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(MinePath)).StatusCode);

        var owner = Guid.NewGuid();
        var category = Category.Create("Keys");
        var draft = Listing.CreateDraft(owner, ListingType.Found);
        Listing found = Open(ListingType.Found, category, owner);
        Listing withdrawn = Open(ListingType.Lost, category, owner);
        withdrawn.Withdraw(owner, withdrawn.Revision);
        Listing recovered = Open(ListingType.Lost, category, owner);
        Listing other = Open(ListingType.Found, category);
        var decision = MatchDecision.CreateSuggested(recovered, other);
        decision.Request(owner, DateTime.UtcNow);
        decision.Respond(decision.FoundListing.AuthorId, DateTime.UtcNow, true);
        db.AddRange(draft, found, withdrawn, Recovery.Confirm(decision, owner, DateTime.UtcNow));
        await db.SaveChangesAsync();
        SignIn(client, factory, owner);

        async Task<JsonElement[]> Items(string query, int total)
        {
            JsonElement page = await client.GetFromJsonAsync<JsonElement>(MinePath + query);
            Assert.Equal(total, page.GetProperty("totalCount").GetInt32());
            return [.. page.GetProperty("items").EnumerateArray()];
        }

        Assert.Equal(4, (await Items("", 4)).Length);
        JsonElement ownDraft = Assert.Single(await Items("?state=Draft", 1));
        Assert.Equal(draft.Id, ownDraft.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, ownDraft.GetProperty("occurredOn").ValueKind);
        Assert.Equal("Open", Assert.Single(await Items("?state=Open", 1)).GetProperty("state").GetString());
        Assert.Equal(2, (await Items("?type=Found", 2)).Length);
        Assert.Equal(2, (await Items("?state=Closed", 2)).Length);
        Assert.Equal("Recovered", Assert.Single(await Items("?closureReason=Recovered", 1)).GetProperty("closureReason").GetString());
        Assert.Equal(found.Id, Assert.Single(await Items("?type=Found&state=Open", 1)).GetProperty("id").GetGuid());
        Assert.Equal("Withdrawn", Assert.Single(await Items("?state=Closed&closureReason=Withdrawn", 1)).GetProperty("closureReason").GetString());
        Assert.Empty(await Items("?type=Found&closureReason=Recovered", 0));
        JsonElement first = Assert.Single(await Items("?pageSize=1", 4));
        JsonElement second = Assert.Single(await Items("?pageSize=1&pageIndex=1", 4));
        Assert.NotEqual(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(MinePath + "?state=Unknown")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(MinePath + "?pageSize=2&pageIndex=2147483647")).StatusCode);
        SignIn(client, factory, other.AuthorId);
        Assert.Equal(other.Id, Assert.Single(await Items("", 1)).GetProperty("id").GetGuid());
    }

    [Theory]
    [InlineData("confirm-recovery", HttpStatusCode.OK)]
    [InlineData("cancel-acceptance", HttpStatusCode.NoContent)]
    public async Task HandoverChatIsPrivateAndClosesWithTheDecision(string closeAction, HttpStatusCode closeStatus)
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        using ListingsDbContext db = factory.CreateDbContext();
        var category = Category.Create("Backpack");
        Listing lost = Open(ListingType.Lost, category);
        Listing found = Open(ListingType.Found, category);
        var decision = MatchDecision.CreateSuggested(lost, found);
        decision.Request(lost.AuthorId, DateTime.UtcNow);
        db.Add(decision);
        await db.SaveChangesAsync();

        string matchUrl = $"/api/match-decisions/{decision.Id}";
        string messages = matchUrl + "/messages";
        var messageId = Guid.NewGuid();
        Task<HttpResponseMessage> Send(Guid id, string text) => client.PostAsJsonAsync(messages, new
        {
            clientMessageId = id,
            text
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(messages)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(messageId, "Hello")).StatusCode);
        SignIn(client, factory, lost.AuthorId);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(messages)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(messageId, "Hello")).StatusCode);
        SignIn(client, factory, found.AuthorId);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(matchUrl + "/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(messageId, " ")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(messageId, new string('a', 1001))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Guid.Empty, "Hello")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(messages + "?before=1&after=1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(messages + "?after=0")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(messageId, " Meet at the library? ")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(messageId, " Meet at the library? ")).StatusCode);

        using HttpResponseMessage response = await client.GetAsync(messages);
        Assert.True(response.Headers.CacheControl?.NoStore);
        MatchChatMessageDto sent = Assert.Single((await response.Content.ReadFromJsonAsync<MatchChatPageDto>())!.Items);
        Assert.True(sent.SentByMe);
        Assert.Equal("Meet at the library?", sent.Text);
        Assert.Equal(DateTimeKind.Utc, sent.SentAtUtc.Kind);

        SignIn(client, factory, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(messages)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(Guid.NewGuid(), "Can anyone read this?")).StatusCode);

        SignIn(client, factory, lost.AuthorId);
        MatchChatMessageDto received = Assert.Single((await client.GetFromJsonAsync<MatchChatPageDto>(messages))!.Items);
        Assert.Equal(sent.Id, received.Id);
        Assert.False(received.SentByMe);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(messageId, "Yes, at 2 pm.")).StatusCode);
        MatchChatMessageDto reply = Assert.Single((await client.GetFromJsonAsync<MatchChatPageDto>(messages + "?after=" + sent.Id))!.Items);
        Assert.True(reply.SentByMe);
        Assert.Equal("Yes, at 2 pm.", reply.Text);

        Assert.Equal(closeStatus, (await client.PostAsync(matchUrl + "/" + closeAction, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(messages)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Guid.NewGuid(), "Goodbye")).StatusCode);
        SignIn(client, factory, found.AuthorId);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(messages + "?after=" + reply.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Guid.NewGuid(), "Goodbye")).StatusCode);
        Assert.Equal(2, await db.MatchChatMessages.CountAsync());
    }

    [Fact]
    public async Task HandoverChatPaginatesInChronologicalOrder()
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        using ListingsDbContext db = factory.CreateDbContext();
        var category = Category.Create("Bag");
        Listing lost = Open(ListingType.Lost, category);
        Listing found = Open(ListingType.Found, category);
        var decision = MatchDecision.CreateSuggested(lost, found);
        DateTime now = DateTime.UtcNow;
        decision.Request(lost.AuthorId, now);
        decision.Respond(found.AuthorId, now, true);
        db.Add(decision);
        await db.SaveChangesAsync();
        for (int i = 1; i <= 32; i++)
        {
            db.MatchChatMessages.Add(new MatchChatMessage(decision.Id, lost.AuthorId, Guid.NewGuid(), $"Message {i}", now));
            await db.SaveChangesAsync();
        }

        SignIn(client, factory, found.AuthorId);
        string url = $"/api/match-decisions/{decision.Id}/messages";
        MatchChatPageDto latest = (await client.GetFromJsonAsync<MatchChatPageDto>(url))!;
        Assert.True(latest.HasEarlier);
        Assert.Equal(30, latest.Items.Count);
        Assert.Equal("Message 3", latest.Items[0].Text);
        Assert.Equal("Message 32", latest.Items[^1].Text);

        MatchChatPageDto earlier = (await client.GetFromJsonAsync<MatchChatPageDto>(url + "?before=" + latest.Items[0].Id))!;
        Assert.False(earlier.HasEarlier);
        Assert.Equal(["Message 1", "Message 2"], earlier.Items.Select(message => message.Text));

        MatchChatPageDto forward = (await client.GetFromJsonAsync<MatchChatPageDto>(url + "?after=" + earlier.Items[0].Id))!;
        Assert.Equal(30, forward.Items.Count);
        Assert.Equal(earlier.Items[1], forward.Items[0]);
        Assert.Equal(latest.Items[^2], forward.Items[^1]);
        Assert.Equal(latest.Items[^1], Assert.Single((await client.GetFromJsonAsync<MatchChatPageDto>(url + "?after=" + forward.Items[^1].Id))!.Items));
    }

    private static Listing Open(ListingType type, Category category, Guid? authorId = null)
    {
        Guid owner = authorId ?? Guid.NewGuid();
        var listing = Listing.CreateDraft(owner, type);
        listing.UpdateDetails(owner, listing.Revision, "Keys", "Silver", "Campus", new DateOnly(2025, 1, 1), DateTime.UtcNow);
        listing.AddCategory(owner, listing.Revision, category);
        listing.Publish(owner, listing.Revision, DateTime.UtcNow);
        return listing;
    }

    private static void SignIn(HttpClient client, ListingsApiFactory factory, Guid owner)
    {
        var jwt = new JwtSecurityToken("AuthService", "AuthService", [new Claim("sub", owner.ToString())],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.SigningKey)), SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
    }
}
