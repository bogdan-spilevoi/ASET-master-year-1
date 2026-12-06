using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartLost.BuildingBlocks.Core.Exceptions;
using SmartLost.BuildingBlocks.Infrastructure.Outbox;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Enums;
using SmartLost.ListingsService.Domain.Errors;
using SmartLost.ListingsService.Domain.Events;
using SmartLost.ListingsService.Domain.ValueObjects;
using SmartLost.ListingsService.Infrastructure.Outbox;
using SmartLost.ListingsService.Infrastructure.Persistence;
using SmartLost.ListingsService.Worker;
using Xunit;

namespace SmartLost.ListingsService.UnitTests;

public sealed class ListingSearchSnapshotTests
{
    private static readonly DateTime _now = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void DraftsEmitNothingAndPublicationAndOpenEditsEmitCompleteEligibleSnapshots()
    {
        var owner = Guid.NewGuid();
        var draft = Listing.CreateDraft(owner, ListingType.Found);
        var photo = Photo.Create("drafts/photo", "image/jpeg", 10);
        draft.ReplacePhoto(owner, draft.Revision, photo);
        draft.UpdateDetails(owner, draft.Revision, "Wallet", "Brown", "Library", new DateOnly(2026, 11, 20), _now, "Brown", ["zip", "zip"]);
        draft.AddCategory(owner, draft.Revision, Category.Create("Wallet"));
        draft.AddCategory(owner, draft.Revision, Category.Create("Accessories"));
        Assert.Empty(draft.DomainEvents);

        draft.Publish(owner, draft.Revision, _now);
        ListingSearchState published = Last(draft);
        Assert.Equal((draft.Id, owner, ListingType.Found, ListingState.Open, 1L), (published.ListingId, published.AuthorId, published.Type, published.State, published.ChangeSequence));
        Assert.Equal(draft.Revision, published.Revision);
        Assert.Equal((photo.Id, 1), (published.PhotoId!.Value, published.PhotoRevision!.Value));
        Assert.Equal(["accessories", "wallet"], published.CategoryKeys);
        Assert.Equal(["zip"], published.Traits);
        Assert.Equal(("Brown", "Library", new DateOnly(2026, 11, 20)), (published.Colour, published.Location, published.OccurredOn));
        Assert.True(published.Eligible);

        draft.UpdateDetails(owner, draft.Revision, "Wallet", "Brown", "Cafeteria", new DateOnly(2026, 11, 21), _now);
        ListingSearchState edited = Last(draft);
        Assert.Equal((2L, "Cafeteria", new DateOnly(2026, 11, 21), true), (edited.ChangeSequence, edited.Location, edited.OccurredOn, edited.Eligible));
        draft.RemovePhoto(owner, draft.Revision);
        Assert.Equal((3L, (Guid?)null), (Last(draft).ChangeSequence, Last(draft).PhotoId));
    }

    [Fact]
    public void ReservationReleaseWithdrawalAndRecoveryEmitTheCorrectEligibilityForBothListings()
    {
        Listing lost = Open(ListingType.Lost);
        Listing found = Open(ListingType.Found);
        var decision = MatchDecision.CreateSuggested(lost, found);
        decision.Request(lost.AuthorId, _now);
        decision.Respond(found.AuthorId, _now, true);
        Assert.Equal((MatchingAvailability.Reserved, MatchingAvailability.Reserved), (lost.MatchingAvailability, found.MatchingAvailability));
        Assert.False(Last(lost).Eligible);
        Assert.False(Last(found).Eligible);
        Assert.Equal(ListingState.Open, Last(found).State);

        decision.CancelAcceptance(lost.AuthorId);
        Assert.True(Last(lost).Eligible);
        Assert.True(Last(found).Eligible);

        decision = MatchDecision.CreateSuggested(lost, found);
        decision.Request(lost.AuthorId, _now);
        decision.Respond(found.AuthorId, _now, true);
        Recovery.Confirm(decision, lost.AuthorId, _now);
        Assert.Equal((ListingState.Closed, false), (Last(lost).State, Last(lost).Eligible));
        Assert.Equal((ListingState.Open, false), (Last(found).State, Last(found).Eligible));
        Assert.Equal(MatchingAvailability.Consumed, found.MatchingAvailability);
        Assert.Equal(MatchingAvailability.Consumed, lost.MatchingAvailability);

        Listing otherLost = Open(ListingType.Lost);
        DomainException taken = Assert.Throws<DomainException>(() => MatchDecision.CreateSuggested(otherLost, found).Request(otherLost.AuthorId, _now));
        Assert.Equal(ListingErrors.PairUnavailable, taken.Error);
        Assert.Equal(MatchingAvailability.Available, otherLost.MatchingAvailability);
    }

    [Fact]
    public void WithdrawingAReservedListingReleasesItsCounterpartButKeepsOtherReservations()
    {
        Listing lost = Open(ListingType.Lost);
        Listing found = Open(ListingType.Found);
        Listing secondFound = Open(ListingType.Found);
        var accepted = MatchDecision.CreateSuggested(lost, found);
        accepted.Request(lost.AuthorId, _now);
        accepted.Respond(found.AuthorId, _now, true);
        // A rejected pair with a listing that is reserved elsewhere.
        Listing rejectingLost = Open(ListingType.Lost);
        var rejected = MatchDecision.CreateSuggested(rejectingLost, secondFound);
        rejected.Reject(rejectingLost.AuthorId, _now);
        var reservedElsewhere = MatchDecision.CreateSuggested(Open(ListingType.Lost), secondFound);
        reservedElsewhere.Request(reservedElsewhere.LostListing.AuthorId, _now);
        reservedElsewhere.Respond(secondFound.AuthorId, _now, true);

        found.Withdraw(found.AuthorId, found.Revision);
        accepted.Invalidate();
        Assert.Equal((ListingState.Closed, false), (Last(found).State, Last(found).Eligible));
        Assert.True(Last(lost).Eligible);
        Assert.Equal(MatchingAvailability.Available, lost.MatchingAvailability);

        rejectingLost.Withdraw(rejectingLost.AuthorId, rejectingLost.Revision);
        rejected.Invalidate();
        Assert.False(Last(secondFound).Eligible);
        Assert.Equal(MatchingAvailability.Reserved, secondFound.MatchingAvailability);
    }

    [Fact]
    public void CaptureRequiresLoadedCategoriesAndMapsToTheContract()
    {
        Listing listing = Open(ListingType.Lost);
        ListingSearchSnapshot contract = ListingSearchSnapshots.ToContract(listing.CaptureSearchState());
        Assert.Equal((listing.Id, listing.AuthorId, listing.ChangeSequence, true), (contract.ListingId, contract.OwnerId, contract.ChangeSequence, contract.Eligible));
        Assert.Throws<ArgumentNullException>(() => ListingSearchSnapshots.ToContract(null!));
        typeof(ListingCategory).GetProperty(nameof(ListingCategory.Category))!.SetValue(listing.Categories.Single(), null);
        Assert.Throws<InvalidOperationException>(listing.CaptureSearchState);
    }

    [Fact]
    public async Task OneSaveStagesASnapshotForEveryAffectedListingAndReloadedAggregatesAreComplete()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        await using (ListingsDbContext seed = Context(connection))
        {
            await seed.Database.EnsureCreatedAsync();
        }

        Listing lost = Open(ListingType.Lost, withPhoto: true);
        Listing found = Open(ListingType.Found, category: lost.Categories.Single().Category);
        await using (ListingsDbContext context = Context(connection))
        {
            context.AddRange(lost, found);
            await context.SaveChangesAsync();
            context.Add(MatchDecision.CreateSuggested(lost, found));
            await context.SaveChangesAsync();
        }

        await using (ListingsDbContext context = Context(connection))
        {
            // The withdrawal flow loads listings without explicit Includes; AutoInclude supplies photo and categories.
            ListingLifecycleStore store = new(context);
            Listing loaded = await store.GetOpenAsync(lost.Id, CancellationToken.None);
            loaded.Withdraw(lost.AuthorId, loaded.Revision);
            foreach (MatchDecision decision in await store.GetUnconfirmedAsync(lost.Id, CancellationToken.None))
            {
                decision.Invalidate();
            }

            await context.SaveChangesAsync();
        }

        await using ListingsDbContext verification = Context(connection);
        ListingSearchSnapshot[] snapshots = [.. (await verification.OutboxMessages.AsNoTracking()
            .Where(message => message.Type == ListingSearchSnapshot.RoutingKey).ToListAsync())
            .Select(message => JsonSerializer.Deserialize<ListingSearchSnapshot>(message.Payload, JsonSerializerOptions.Web)!)];
        ListingSearchSnapshot withdrawn = snapshots.Where(item => item.ListingId == lost.Id).MaxBy(item => item.ChangeSequence)!;
        Assert.Equal(3, withdrawn.ChangeSequence);
        Assert.False(withdrawn.Eligible);
        Assert.Equal(lost.Photo!.Id, withdrawn.CurrentPhotoId);
        Assert.Equal(["bag"], withdrawn.CategoryKeys);
        ListingSearchSnapshot counterpart = snapshots.Where(item => item.ListingId == found.Id).MaxBy(item => item.ChangeSequence)!;
        Assert.Equal((2L, true), (counterpart.ChangeSequence, counterpart.Eligible));
        Assert.Equal(5, snapshots.Length);
    }

    [Fact]
    public async Task BackfillStagesEachPublishedListingOnceAndOnlyChangedListingsOnRerun()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        await using ListingsDbContext context = Context(connection);
        await context.Database.EnsureCreatedAsync();
        Listing first = Open(ListingType.Lost, withPhoto: true);
        Listing second = Open(ListingType.Found, category: first.Categories.Single().Category);
        var draft = Listing.CreateDraft(Guid.NewGuid(), ListingType.Lost);
        context.AddRange(first, second, draft);
        await context.SaveChangesAsync();
        await context.OutboxMessages.ExecuteDeleteAsync();
        context.ChangeTracker.Clear();

        ListingSnapshotBackfill backfill = new(context, TimeProvider.System);
        Assert.Equal(new ListingSnapshotBackfillResult(2, 2), await backfill.RunAsync(1, CancellationToken.None));
        Assert.Equal(new ListingSnapshotBackfillResult(2, 0), await backfill.RunAsync(100, CancellationToken.None));
        OutboxMessage staged = await context.OutboxMessages.AsNoTracking()
            .SingleAsync(message => message.Id == ListingSearchSnapshot.BackfillMessageId(first.Id, 1));
        ListingSearchSnapshot snapshot = JsonSerializer.Deserialize<ListingSearchSnapshot>(staged.Payload, JsonSerializerOptions.Web)!;
        Assert.Equal((first.Id, 1L, true, first.Photo!.Id), (snapshot.ListingId, snapshot.ChangeSequence, snapshot.Eligible, snapshot.CurrentPhotoId!.Value));
        Assert.Equal((ListingSearchSnapshot.RoutingKey, 1, 0), (staged.Type, staged.Version, staged.AttemptCount));

        Listing reloaded = await new ListingLifecycleStore(context).GetOpenAsync(second.Id, CancellationToken.None);
        reloaded.Withdraw(reloaded.AuthorId, reloaded.Revision);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        Assert.Equal(new ListingSnapshotBackfillResult(2, 1), await backfill.RunAsync(100, CancellationToken.None));
        OutboxMessage rerun = await context.OutboxMessages.AsNoTracking()
            .SingleAsync(message => message.Id == ListingSearchSnapshot.BackfillMessageId(second.Id, 2));
        Assert.False(JsonSerializer.Deserialize<ListingSearchSnapshot>(rerun.Payload, JsonSerializerOptions.Web)!.Eligible);
        Assert.DoesNotContain(await context.OutboxMessages.AsNoTracking().ToListAsync(), message => message.Payload.Contains(draft.Id.ToString(), StringComparison.Ordinal));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => backfill.RunAsync(0, CancellationToken.None));
    }

    [Fact]
    public void BackfillMessageIdsAreStablePerListingAndSequence()
    {
        var listing = Guid.NewGuid();
        Assert.Equal(ListingSearchSnapshot.BackfillMessageId(listing, 3), ListingSearchSnapshot.BackfillMessageId(listing, 3));
        Assert.NotEqual(ListingSearchSnapshot.BackfillMessageId(listing, 3), ListingSearchSnapshot.BackfillMessageId(listing, 4));
        Assert.NotEqual(ListingSearchSnapshot.BackfillMessageId(listing, 3), ListingSearchSnapshot.BackfillMessageId(Guid.NewGuid(), 3));
    }

    [Fact]
    public async Task BackfillModeRunsOnceStopsTheHostAndReportsFailureThroughTheExitCode()
    {
        using IHost host = WorkerProgram.BuildHost(["--Worker:Mode", "Backfill", "--ConnectionStrings:ListingsDatabase",
            "Host=unused;Database=worker", "--SnapshotBackfill:BatchSize", "25"]);
        Assert.IsType<ListingSnapshotBackfillService>(Assert.Single(host.Services.GetServices<IHostedService>()));
        Assert.Equal(25, host.Services.GetRequiredService<IOptions<ListingSnapshotBackfillOptions>>().Value.BatchSize);
        using (IServiceScope scope = host.Services.CreateScope())
        {
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<ListingSnapshotBackfill>());
        }

        using IHost invalid = WorkerProgram.BuildHost(["--Worker:Mode", "Backfill", "--ConnectionStrings:ListingsDatabase",
            "Host=unused;Database=worker", "--SnapshotBackfill:BatchSize", "0"]);
        Assert.Throws<OptionsValidationException>(() => invalid.Services.GetRequiredService<IOptions<ListingSnapshotBackfillOptions>>().Value);

        await using SqliteConnection migrated = new("Data Source=:memory:");
        await migrated.OpenAsync();
        await RunServiceAsync(migrated, createSchema: true);
        Assert.Equal(0, Environment.ExitCode);
        try
        {
            // No schema: the first query fails, the host is still stopped and the exit code reports the failure.
            await using SqliteConnection empty = new("Data Source=:memory:");
            await empty.OpenAsync();
            await RunServiceAsync(empty, createSchema: false);
            Assert.Equal(1, Environment.ExitCode);
        }
        finally
        {
            Environment.ExitCode = 0;
        }
    }

    private static async Task RunServiceAsync(SqliteConnection connection, bool createSchema)
    {
        ServiceCollection services = new();
        services.AddScoped(_ => Context(connection));
        services.AddScoped(provider => new ListingSnapshotBackfill(provider.GetRequiredService<ListingsDbContext>(), TimeProvider.System));
        await using ServiceProvider provider = services.BuildServiceProvider();
        if (createSchema)
        {
            await using AsyncServiceScope scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ListingsDbContext>().Database.EnsureCreatedAsync();
        }

        StoppingLifetime lifetime = new();
        ListingSnapshotBackfillService service = new(provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ListingSnapshotBackfillOptions()), lifetime, NullLogger<ListingSnapshotBackfillService>.Instance);
        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!;
        Assert.True(lifetime.Stopped);
    }

    private static ListingSearchState Last(Listing listing)
    {
        return Assert.IsType<ListingChanged>(listing.DomainEvents.Last()).Snapshot;
    }

    private static Listing Open(ListingType type, bool withPhoto = false, Category? category = null)
    {
        var owner = Guid.NewGuid();
        var listing = Listing.CreateDraft(owner, type);
        if (withPhoto)
        {
            listing.ReplacePhoto(owner, listing.Revision, Photo.Create("drafts/photo", "image/png", 12));
        }

        listing.UpdateDetails(owner, listing.Revision, "Bag", "Blue bag", "Library", new DateOnly(2026, 11, 16), _now);
        listing.AddCategory(owner, listing.Revision, category ?? Category.Create("bag"));
        listing.Publish(owner, listing.Revision, _now);
        return listing;
    }

    private static ListingsDbContext Context(SqliteConnection connection)
    {
        return new(new DbContextOptionsBuilder<ListingsDbContext>().UseSqlite(connection).Options);
    }

    private sealed class StoppingLifetime : IHostApplicationLifetime
    {
        public bool Stopped
        {
            get; private set;
        }

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
            Stopped = true;
        }
    }
}
