using Microsoft.EntityFrameworkCore;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Domain.ValueObjects;

namespace SmartLost.MatchingService.Infrastructure.Persistence;

public sealed class PublishedEmbeddingWork(MatchingDbContext context) : IPublishedEmbeddingWork
{
    public async Task<bool> ScheduleAsync(Guid listingId, EmbeddingVersion version, DateTime nowUtc, DateTime? publicationStartedAtUtc,
        CancellationToken cancellationToken)
    {
        // The projection upsert and this insert run in one transaction. For equal or older
        // deliveries, use the stored projection and leave existing retry/lease state intact.
        List<bool> rows = await context.Database.SqlQuery<bool>($"""
            /* smartlost:write */
            WITH target AS (
                SELECT listing."Id", listing."CurrentPhotoId", listing."CurrentPhotoRevision", EXISTS (
                    SELECT 1 FROM "ImageEmbeddings" AS embedding
                    WHERE embedding."ListingId" = listing."Id" AND embedding."PhotoId" = listing."CurrentPhotoId"
                      AND embedding."PhotoRevision" = listing."CurrentPhotoRevision"
                      AND embedding."ModelVersion" = {version.ModelVersion}
                      AND embedding."PreprocessingVersion" = {version.PreprocessingVersion}
                ) AS "AlreadyEmbedded"
                FROM "SearchListings" AS listing
                WHERE listing."Id" = {listingId} AND listing."Eligible" AND listing."CurrentPhotoId" IS NOT NULL
            ), staged AS (
                INSERT INTO "EmbeddingPreparationTasks" ("Id", "ListingId", "PhotoId", "PhotoRevision",
                    "ModelVersion", "PreprocessingVersion", "State", "AttemptCount", "NextAttemptAtUtc", "IsPublicationWork",
                    "PublicationStartedAtUtc")
                SELECT {Guid.NewGuid()}, "Id", "CurrentPhotoId", "CurrentPhotoRevision", {version.ModelVersion},
                    {version.PreprocessingVersion}, 'Pending', 0, {nowUtc}, TRUE, {publicationStartedAtUtc}
                FROM target WHERE NOT "AlreadyEmbedded"
                ON CONFLICT ("ListingId", "PhotoId", "PhotoRevision", "ModelVersion", "PreprocessingVersion")
                DO UPDATE SET "IsPublicationWork" = TRUE, "State" = 'Pending', "AttemptCount" = 0,
                    "NextAttemptAtUtc" = EXCLUDED."NextAttemptAtUtc", "LeaseId" = NULL, "LeaseExpiresAtUtc" = NULL, "LastError" = NULL,
                    "PublicationStartedAtUtc" = EXCLUDED."PublicationStartedAtUtc"
                WHERE NOT "EmbeddingPreparationTasks"."IsPublicationWork" OR "EmbeddingPreparationTasks"."State" = 'Obsolete'
            )
            SELECT COALESCE((SELECT "AlreadyEmbedded" FROM target), FALSE) AS "Value"
            """).ToListAsync(cancellationToken);
        return rows[0];
    }

    public async Task<bool> LockCurrentPhotoAsync(Guid listingId, PhotoReference photo, CancellationToken cancellationToken)
    {
        // Lock the current projection until the vector and task state commit.
        return await context.Database.SqlQuery<bool>($"""
            SELECT COALESCE((
                SELECT "Eligible" AND "CurrentPhotoId" = {photo.PhotoId} AND "CurrentPhotoRevision" = {photo.Revision}
                FROM "SearchListings" WHERE "Id" = {listingId} FOR SHARE
            ), FALSE) AS "Value"
            """).SingleAsync(cancellationToken);
    }
}
