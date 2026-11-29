using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Domain.Entities;
using SmartLost.MatchingService.Infrastructure.Persistence;

namespace SmartLost.MatchingService.Infrastructure.Analysis;

public sealed class PublishedTraitsScheduler(MatchingDbContext db) : IPublishedTraitsWork
{
    private const int BatchSize = 100;

    public async Task StageCurrentAsync(Guid listingId, DateTime now, CancellationToken cancellationToken)
    {
        DraftPhotoTarget[] targets = await EligibleTargets(db.SearchListings.Where(row => row.Id == listingId)).ToArrayAsync(cancellationToken);
        await StageAsync(targets, now, cancellationToken);
    }

    public async Task<Guid?> BackfillBatchAsync(Guid? after, DateTime now, CancellationToken token)
    {
        // Advance through all projections, including ineligible rows, to bound each startup pass.
        IQueryable<SearchListing> query = db.SearchListings.AsNoTracking().Where(row => row.ChangeSequence > 0);
        if (after is Guid id)
        {
            query = query.Where(row => row.Id.CompareTo(id) > 0);
        }

        var page = await query.OrderBy(row => row.Id).Take(BatchSize)
            .Select(row => new { row.Id, row.Eligible, row.CurrentPhotoId, row.CurrentPhotoRevision }).ToArrayAsync(token);
        DraftPhotoTarget[] targets = [.. page.Where(row => row.Eligible && row.CurrentPhotoId.HasValue && row.CurrentPhotoRevision.HasValue)
            .Select(row => new DraftPhotoTarget(row.Id, row.CurrentPhotoId!.Value, row.CurrentPhotoRevision!.Value))];
        await StageAsync(targets, now, token);
        return page.Length == BatchSize ? page[^1].Id : null;
    }

    private static IQueryable<DraftPhotoTarget> EligibleTargets(IQueryable<SearchListing> query)
    {
        return query.AsNoTracking().Where(row => row.ChangeSequence > 0 && row.Eligible &&
                row.CurrentPhotoId.HasValue && row.CurrentPhotoRevision.HasValue)
            .Select(row => new DraftPhotoTarget(row.Id, row.CurrentPhotoId!.Value, row.CurrentPhotoRevision!.Value));
    }

    private async Task StageAsync(DraftPhotoTarget[] targets, DateTime now, CancellationToken token)
    {
        if (targets.Length == 0)
        {
            return;
        }

        // Share the draft traits request ID, including existing ready, busy, or failed work.
        string batch = JsonSerializer.Serialize(targets.Select(photo => new
        {
            id = photo.RequestId(DraftAnalysisKind.Traits),
            listing = photo.ListingId,
            photo = photo.PhotoId,
            revision = photo.PhotoRevision
        }));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PhotoAnalyses" ("Id", "ListingId", "PhotoId", "PhotoRevision", "Kind", "State", "Attempt", "AvailableAt", "Lease")
            SELECT target.id, target.listing, target.photo, target.revision, {(int)DraftAnalysisKind.Traits}, 'Pending', 0, {now}, {Guid.Empty}
            FROM jsonb_to_recordset({batch}::jsonb) AS target(id uuid, listing uuid, photo uuid, revision integer)
            JOIN "SearchListings" l ON l."Id" = target.listing AND l."Eligible"
                AND l."CurrentPhotoId" = target.photo AND l."CurrentPhotoRevision" = target.revision
            WHERE NOT EXISTS (SELECT 1 FROM "PhotoAnalyses" existing WHERE existing."Id" = target.id)
                AND NOT EXISTS (
                    SELECT 1 FROM "PhotoAnalyses" existing WHERE existing."ListingId" = target.listing
                        AND existing."PhotoId" = target.photo AND existing."PhotoRevision" = target.revision
                        AND existing."Kind" = {(int)DraftAnalysisKind.Traits} AND existing."State" = 'Ready'
                        AND existing."ErrorCode" IS NULL AND existing."ModelVersion" = 'qwen3-vl-4b-instruct:image-labels-v1')
            ON CONFLICT ("Id") DO NOTHING
            """, token);
    }
}
