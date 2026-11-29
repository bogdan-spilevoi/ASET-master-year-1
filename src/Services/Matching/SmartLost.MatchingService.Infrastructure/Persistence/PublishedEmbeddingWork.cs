using Microsoft.EntityFrameworkCore;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Domain.ValueObjects;

namespace SmartLost.MatchingService.Infrastructure.Persistence;

public sealed class PublishedEmbeddingWork(MatchingDbContext context) : IPublishedEmbeddingWork
{
    public async Task ScheduleAsync(Guid listingId, EmbeddingVersion version, DateTime nowUtc, CancellationToken cancellationToken)
    {
        // The projection upsert and this insert run in one transaction. For equal or older
        // deliveries, use the stored projection and leave existing retry/lease state intact.
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "EmbeddingPreparationTasks" ("Id", "ListingId", "PhotoId", "PhotoRevision",
                "ModelVersion", "PreprocessingVersion", "State", "AttemptCount", "NextAttemptAtUtc", "IsPublicationWork")
            SELECT {Guid.NewGuid()}, listing."Id", listing."CurrentPhotoId", listing."CurrentPhotoRevision",
                {version.ModelVersion}, {version.PreprocessingVersion}, 'Pending', 0, {nowUtc}, TRUE
            FROM "SearchListings" AS listing
            WHERE listing."Id" = {listingId} AND listing."Eligible" AND listing."CurrentPhotoId" IS NOT NULL
              AND NOT EXISTS (
                  SELECT 1 FROM "ImageEmbeddings" AS embedding
                  WHERE embedding."ListingId" = listing."Id" AND embedding."PhotoId" = listing."CurrentPhotoId"
                    AND embedding."PhotoRevision" = listing."CurrentPhotoRevision"
                    AND embedding."ModelVersion" = {version.ModelVersion}
                    AND embedding."PreprocessingVersion" = {version.PreprocessingVersion})
            ON CONFLICT ("ListingId", "PhotoId", "PhotoRevision", "ModelVersion", "PreprocessingVersion")
            DO UPDATE SET "IsPublicationWork" = TRUE, "State" = 'Pending', "AttemptCount" = 0,
                "NextAttemptAtUtc" = EXCLUDED."NextAttemptAtUtc", "LeaseId" = NULL, "LeaseExpiresAtUtc" = NULL, "LastError" = NULL
            WHERE NOT "EmbeddingPreparationTasks"."IsPublicationWork" OR "EmbeddingPreparationTasks"."State" = 'Obsolete'
            """, cancellationToken);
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
