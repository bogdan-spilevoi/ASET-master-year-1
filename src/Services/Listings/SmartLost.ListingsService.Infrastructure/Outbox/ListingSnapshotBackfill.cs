using System.Text;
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
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 1000);
        int scanned = 0;
        int staged = 0;
        Guid? after = null;
        while (true)
        {
            // Read each aggregate and its related data from a single statement.
            IQueryable<Listing> published = db.Listings.AsNoTracking().AsSingleQuery().Where(listing => listing.ChangeSequence > 0);
            if (after is Guid id)
            {
                published = published.Where(listing => listing.Id.CompareTo(id) > 0);
            }

            List<Listing> batch = await published.OrderBy(listing => listing.Id).Take(batchSize).ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                break;
            }

            staged += await StageBatchAsync(batch, cancellationToken);
            scanned += batch.Count;
            if (batch.Count < batchSize)
            {
                break;
            }
            after = batch[^1].Id;
        }

        return new ListingSnapshotBackfillResult(scanned, staged);
    }

    internal Task<int> StageBatchAsync(List<Listing> batch, CancellationToken token)
    {
        var sql = new StringBuilder("""
            INSERT INTO "OutboxMessages" ("Id", "Type", "Version", "Payload", "OccurredOn", "AttemptCount")
            VALUES
            """);
        var parameters = new List<object>(batch.Count * 5);
        foreach (Listing listing in batch)
        {
            token.ThrowIfCancellationRequested();
            OutboxEnvelope envelope = ListingSearchSnapshots.ToEnvelope(
                ListingSearchSnapshot.BackfillMessageId(listing.Id, listing.ChangeSequence), listing.CaptureSearchState(), clock.GetUtcNow());
            int offset = parameters.Count;
            sql.Append(System.Globalization.CultureInfo.InvariantCulture,
                $" ({{{offset}}}, {{{offset + 1}}}, {{{offset + 2}}}, {{{offset + 3}}}, {{{offset + 4}}}, 0),");
            parameters.AddRange([envelope.Id, envelope.Type, envelope.Version, envelope.Payload, envelope.OccurredOn]);
        }

        sql.Length--;
        sql.Append(""" ON CONFLICT ("Id") DO NOTHING""");
        return db.Database.ExecuteSqlRawAsync(sql.ToString(), parameters, token);
    }
}
