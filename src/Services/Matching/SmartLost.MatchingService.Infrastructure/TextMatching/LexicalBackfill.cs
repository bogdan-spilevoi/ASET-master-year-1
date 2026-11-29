using Microsoft.EntityFrameworkCore;
using SmartLost.MatchingService.Infrastructure.Persistence;

namespace SmartLost.MatchingService.Infrastructure.TextMatching;

public sealed class LexicalBackfill(MatchingDbContext db)
{
    public Task<int> BackfillBatchAsync(CancellationToken token)
    {
        return db.Database.ExecuteSqlRawAsync("""
            WITH batch AS (
                SELECT "Id" FROM "SearchListings"
                WHERE NOT "LexicallyIndexed" AND "Eligible" AND "ChangeSequence" > 0 AND "CurrentPhotoId" IS NOT NULL
                ORDER BY "Id" LIMIT 100 FOR UPDATE SKIP LOCKED
            )
            UPDATE "SearchListings" listing SET "LexicallyIndexed" = true FROM batch WHERE listing."Id" = batch."Id"
            """, token);
    }
}
