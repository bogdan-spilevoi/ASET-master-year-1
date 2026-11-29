using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Infrastructure.Persistence;

namespace SmartLost.MatchingService.Infrastructure.Focus;

public sealed class PhotoFocusStore(MatchingDbContext db, TimeProvider clock)
{
    public async Task<FocusOverview> ReadAsync(DraftPhotoTarget photo, Guid? operationId, CancellationToken token)
    {
        var result = await (from selection in Selections(photo).AsNoTracking()
                            join job in Jobs(photo).AsNoTracking().Where(job => job.Id == operationId)
                                on selection.ListingId equals job.ListingId into jobs
                            from job in jobs.DefaultIfEmpty()
                            select new
                            {
                                selection.SelectedCropId,
                                selection.ActiveCropId,
                                JobId = (Guid?)job.Id,
                                job.State,
                                job.RequestJson,
                                job.ProposalsJson,
                                job.ErrorCode,
                                job.RepresentationId
                            })
            .SingleOrDefaultAsync(token);
        FocusOperation? operation = result?.JobId is Guid id
            ? ToOperation(id, result.State, result.RequestJson, result.ProposalsJson, result.ErrorCode, result.RepresentationId)
            : null;
        return new FocusOverview(photo, result?.SelectedCropId, result?.ActiveCropId, operation);
    }

    public async Task<FocusOverview?> SubmitAsync(DraftPhotoTarget photo, FocusRequest request, CancellationToken token)
    {
        DateTime now = clock.GetUtcNow().UtcDateTime;
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PhotoFocusSelections" ("ListingId", "PhotoId", "PhotoRevision")
            VALUES ({photo.ListingId}, {photo.PhotoId}, {photo.PhotoRevision})
            ON CONFLICT DO NOTHING
            """, token);
        List<PhotoFocusSelection> locked = await db.Set<PhotoFocusSelection>().FromSqlInterpolated($"""
            SELECT * FROM "PhotoFocusSelections" WHERE "ListingId" = {photo.ListingId}
            AND "PhotoId" = {photo.PhotoId} AND "PhotoRevision" = {photo.PhotoRevision} FOR UPDATE
            """).ToListAsync(token);
        PhotoFocusSelection selection = locked.Single();
        string json = JsonSerializer.Serialize(request, JsonSerializerOptions.Web);
        PhotoFocusJob? job = await db.Set<PhotoFocusJob>().FindAsync([request.OperationId], token);
        if (job is null)
        {
            if (request.Box is not null && request.ExpectedSelectionId != selection.SelectedCropId)
            {
                return null;
            }
            job = new PhotoFocusJob
            {
                Id = request.OperationId,
                ListingId = photo.ListingId,
                PhotoId = photo.PhotoId,
                PhotoRevision = photo.PhotoRevision,
                RepresentationId = request.Box is null ? null : Guid.NewGuid(),
                RequestJson = json,
                DueAt = now
            };
            if (request.Box is not null)
            {
                selection.SelectedCropId = job.Id;
            }
            db.Add(job);
        }
        else if (job.ListingId != photo.ListingId || job.PhotoId != photo.PhotoId || job.PhotoRevision != photo.PhotoRevision ||
            job.RequestJson != json)
        {
            return null;
        }
        else if (job.State == "Failed" && (request.Box is null || selection.SelectedCropId == job.Id))
        {
            job.State = "Pending";
            job.ErrorCode = null;
            job.Attempt = 0;
            job.DueAt = now;
        }

        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new FocusOverview(photo, selection.SelectedCropId, selection.ActiveCropId,
            ToOperation(job.Id, job.State, job.RequestJson, job.ProposalsJson, job.ErrorCode, job.RepresentationId));
    }

    private IQueryable<PhotoFocusSelection> Selections(DraftPhotoTarget photo)
    {
        return db.Set<PhotoFocusSelection>().Where(row => row.ListingId == photo.ListingId && row.PhotoId == photo.PhotoId &&
            row.PhotoRevision == photo.PhotoRevision);
    }

    private IQueryable<PhotoFocusJob> Jobs(DraftPhotoTarget photo)
    {
        return db.Set<PhotoFocusJob>().Where(row => row.ListingId == photo.ListingId && row.PhotoId == photo.PhotoId &&
            row.PhotoRevision == photo.PhotoRevision);
    }

    private static FocusOperation ToOperation(Guid id, string state, string requestJson, string? proposalsJson, string? errorCode,
        Guid? representationId)
    {
        return new FocusOperation(id, state, JsonSerializer.Deserialize<FocusRequest>(requestJson, JsonSerializerOptions.Web)!.Box,
            proposalsJson is null ? null : JsonSerializer.Deserialize<FocusProposals>(proposalsJson, JsonSerializerOptions.Web),
            errorCode, representationId);
    }
}
