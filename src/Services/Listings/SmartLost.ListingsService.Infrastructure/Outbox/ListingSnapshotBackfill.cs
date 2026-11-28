using Microsoft.EntityFrameworkCore;
using SmartLost.BuildingBlocks.Application.Outbox;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Infrastructure.Persistence;

namespace SmartLost.ListingsService.Infrastructure.Outbox;

/// <summary>
/// Stages the current search snapshot of every published listing through the normal Outbox. Message IDs are
/// derived from listing ID and change sequence, so a rerun adds rows only for listings that changed since.
/// </summary>
public sealed class ListingSnapshotBackfill(ListingsDbContext db, TimeProvider clock)
{
    public async Task<ListingSnapshotBackfillResult> RunAsync(int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        // Drafts have sequence 0. Listings published after this read emit their own lifecycle snapshot.
        Guid[] published = await db.Listings.AsNoTracking().Where(listing => listing.ChangeSequence > 0)
            .OrderBy(listing => listing.Id).Select(listing => listing.Id).ToArrayAsync(cancellationToken);
        int staged = 0;
        foreach (Guid[] batch in published.Chunk(batchSize))
        {
            // One statement per batch, so each listing's row, photo and categories come from the same database snapshot.
            List<Listing> listings = await db.Listings.AsNoTracking().AsSingleQuery()
                .Where(listing => batch.Contains(listing.Id)).ToListAsync(cancellationToken);
            foreach (Listing listing in listings)
            {
                OutboxEnvelope envelope = ListingSearchSnapshots.ToEnvelope(
                    ListingSearchSnapshot.BackfillMessageId(listing.Id, listing.ChangeSequence), listing.CaptureSearchState(), clock.GetUtcNow());
                staged += await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "OutboxMessages" ("Id", "Type", "Version", "Payload", "OccurredOn", "AttemptCount")
                    VALUES ({envelope.Id}, {envelope.Type}, {envelope.Version}, {envelope.Payload}, {envelope.OccurredOn}, 0)
                    ON CONFLICT ("Id") DO NOTHING
                    """, cancellationToken);
            }
        }

        return new ListingSnapshotBackfillResult(published.Length, staged);
    }
}
