using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Infrastructure.Persistence;
using SmartLost.MatchingService.Infrastructure.Persistence.Repositories;
using SmartLost.MatchingService.Infrastructure.TextMatching;

namespace SmartLost.MatchingService.Infrastructure.AutomaticSuggestions;

public sealed class AutomaticSuggestionWork(MatchingDbContext db, MatchingOptions options)
{
    private static readonly string _textRank = TextSuggestionSearch.WithScoring("""
        batch AS MATERIALIZED (SELECT * FROM text_candidates),

        """) + """
        , automatic_rank AS (
            SELECT "Id" AS "ListingId", "CurrentPhotoId" AS "PhotoId", "CurrentPhotoRevision" AS "PhotoRevision",
                "VisualSimilarity" AS "Similarity", "MatchScore" AS "Score"
            FROM final
        )
        """ + Persist;

    private const string VisualRank = """
        , automatic_rank AS (
            SELECT "ListingId", "PhotoId", "PhotoRevision", 1 - "Distance" AS "Similarity", 1 - "RankDistance" AS "Score"
            FROM ranked
            WHERE "Distance" IS NOT NULL
        )
        """ + Persist;

    private const string Persist = """
        , evaluated AS MATERIALIZED (
            SELECT CASE WHEN s."Type" = 'Lost' THEN s."Id" ELSE r."ListingId" END AS "LostId",
                CASE WHEN s."Type" = 'Lost' THEN r."ListingId" ELSE s."Id" END AS "FoundId",
                CASE WHEN s."Type" = 'Lost' THEN s."CurrentPhotoId" ELSE r."PhotoId" END AS "LostPhotoId",
                CASE WHEN s."Type" = 'Lost' THEN s."CurrentPhotoRevision" ELSE r."PhotoRevision" END AS "LostPhotoRevision",
                CASE WHEN s."Type" = 'Lost' THEN r."PhotoId" ELSE s."CurrentPhotoId" END AS "FoundPhotoId",
                CASE WHEN s."Type" = 'Lost' THEN r."PhotoRevision" ELSE s."CurrentPhotoRevision" END AS "FoundPhotoRevision",
                r."Similarity", r."Score"
            FROM source s CROSS JOIN automatic_rank r
        ), affected_lost AS MATERIALIZED (
            SELECT DISTINCT e."LostId"
            FROM evaluated e
            LEFT JOIN "AutomaticSuggestionPairs" p USING ("LostId", "FoundId")
            WHERE (p."LostPhotoId", p."LostPhotoRevision", p."FoundPhotoId", p."FoundPhotoRevision")
                IS DISTINCT FROM (e."LostPhotoId", e."LostPhotoRevision", e."FoundPhotoId", e."FoundPhotoRevision")
        ), removed AS (
            DELETE FROM "AutomaticSuggestionPairs" p
            WHERE (p."LostId" = @listing_id OR p."FoundId" = @listing_id)
                AND NOT EXISTS (SELECT 1 FROM evaluated e WHERE e."LostId" = p."LostId" AND e."FoundId" = p."FoundId")
        ), saved AS (
            INSERT INTO "AutomaticSuggestionPairs" AS p ("LostId", "FoundId", "LostPhotoId", "LostPhotoRevision",
                "FoundPhotoId", "FoundPhotoRevision", "Similarity", "Score")
            SELECT "LostId", "FoundId", "LostPhotoId", "LostPhotoRevision", "FoundPhotoId", "FoundPhotoRevision", "Similarity", "Score"
            FROM evaluated
            ON CONFLICT ("LostId", "FoundId") DO UPDATE SET
                "LostPhotoId" = EXCLUDED."LostPhotoId", "LostPhotoRevision" = EXCLUDED."LostPhotoRevision",
                "FoundPhotoId" = EXCLUDED."FoundPhotoId", "FoundPhotoRevision" = EXCLUDED."FoundPhotoRevision",
                "Similarity" = EXCLUDED."Similarity", "Score" = EXCLUDED."Score"
            WHERE (p."LostPhotoId", p."LostPhotoRevision", p."FoundPhotoId", p."FoundPhotoRevision", p."Similarity", p."Score")
                IS DISTINCT FROM (EXCLUDED."LostPhotoId", EXCLUDED."LostPhotoRevision", EXCLUDED."FoundPhotoId",
                    EXCLUDED."FoundPhotoRevision", EXCLUDED."Similarity", EXCLUDED."Score")
        )
        INSERT INTO "AutomaticSuggestionVersions" AS versions ("ListingId", "Version")
        SELECT "LostId", 1 FROM affected_lost
        ON CONFLICT ("ListingId") DO UPDATE SET "Version" = versions."Version" + 1
        """;

    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        WorkItem? work = null;
        try
        {
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            // Both report types enqueue work. Serialize writes to canonical pairs and Lost suggestion versions.
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT pg_try_advisory_xact_lock(641808, 1) AS "Value"
                """).SingleAsync(cancellationToken))
            {
                return false;
            }

            work = await db.Database.SqlQuery<WorkItem>($"""
                SELECT w."ListingId", w."Token", s."SourceRevision"
                FROM "AutomaticSuggestionWork" w LEFT JOIN "SearchListings" s ON s."Id" = w."ListingId"
                WHERE w."AvailableAt" <= clock_timestamp()
                ORDER BY w."AvailableAt", w."ListingId"
                LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);
            if (work is null)
            {
                return false;
            }

            await ProcessAsync(work, cancellationToken);
            // A newer event committed during scoring will keep its own token and be processed next.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM "AutomaticSuggestionWork" WHERE "ListingId" = {work.ListingId} AND "Token" = {work.Token}
                """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (Exception) when (work is not null && !cancellationToken.IsCancellationRequested)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AutomaticSuggestionWork" SET "AvailableAt" = clock_timestamp() + interval '10 seconds'
                WHERE "ListingId" = {work.ListingId} AND "Token" = {work.Token}
                """, cancellationToken);
            throw;
        }
    }

    private Task<int> ProcessAsync(WorkItem work, CancellationToken cancellationToken)
    {
        if (work.SourceRevision is not int revision)
        {
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM "AutomaticSuggestionPairs" WHERE "LostId" = {work.ListingId} OR "FoundId" = {work.ListingId}
                """, cancellationToken);
        }

        string visualSql = VisualSuggestionSearch.RankingSql(options) + VisualRank;
        return options.UseTextFirstSuggestions
            ? db.Database.ExecuteSqlRawAsync(_textRank, TextSuggestionSearch.ScoringParameters(options, work.ListingId, revision, null), cancellationToken)
            : db.Database.ExecuteSqlRawAsync(visualSql,
                VisualSuggestionSearch.RankingParameters(options, work.ListingId, revision, int.MaxValue, null), cancellationToken);
    }

    private sealed record WorkItem(Guid ListingId, Guid Token, int? SourceRevision);
}
