using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Enums;
using SmartLost.ListingsService.Infrastructure.Persistence;

namespace SmartLost.ListingsService.Infrastructure.Outbox;

public sealed class CatalogSnapshotRefresh(ListingsDbContext db, ListingSnapshotBackfill snapshots)
{
    public async Task<bool> ProcessBatchAsync(int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 1000);
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        List<CatalogRefreshCursor> jobs = await db.Database.SqlQueryRaw<CatalogRefreshCursor>("""
            SELECT "CategoryId", "AfterListingId" FROM "CatalogSearchRefresh"
            ORDER BY "CategoryId" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);

        if (jobs.Count == 0)
        {
            return false;
        }

        CatalogRefreshCursor job = jobs[0];
        // Take listing locks in UUID order and advance the same sequence used by owner edits and withdrawals.
        // Read the aggregate in a second statement after those locks are held.
        Guid after = job.AfterListingId.GetValueOrDefault();
        List<Guid> ids = await db.Database.SqlQuery<Guid>($"""
            WITH batch AS (
                SELECT listing."Id" FROM "ListingCategories" assignment
                JOIN "Listings" listing ON listing."Id" = assignment."ListingId"
                WHERE assignment."CategoryId" = {job.CategoryId} AND assignment."ListingId" > {after}
                    AND listing."State" = {(int)ListingState.Open} AND listing."ChangeSequence" > 0
                ORDER BY assignment."ListingId" LIMIT {batchSize} FOR UPDATE OF listing
            )
            UPDATE "Listings" listing SET "ChangeSequence" = listing."ChangeSequence" + 1
            FROM batch WHERE listing."Id" = batch."Id" RETURNING listing."Id" AS "Value"
            """).ToListAsync(cancellationToken);

        if (ids.Count > 0)
        {
            List<Listing> listings = await db.Listings.AsNoTracking().AsSingleQuery().Where(row => ids.Contains(row.Id))
                .ToListAsync(cancellationToken);
            await snapshots.StageBatchAsync(listings, cancellationToken);
        }

        if (ids.Count < batchSize)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""DELETE FROM "CatalogSearchRefresh" WHERE "CategoryId" = {job.CategoryId}""", cancellationToken);
        }
        else
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "CatalogSearchRefresh" SET "AfterListingId" = {ids.Max()} WHERE "CategoryId" = {job.CategoryId}
                """, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
