using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Services;

namespace SmartLost.MatchingService.Infrastructure.Persistence.Repositories;

public sealed class VisualSuggestionSearch(MatchingDbContext context, MatchingOptions options) : IVisualSuggestionSearch
{
    // A single PostgreSQL statement uses one snapshot for status, ranking and cursor validation.
    private const string SearchQuery = """
        WITH source AS (
            SELECT l."Id", l."SourceRevision", l."Type", l."AuthorId", l."OccurredOn", l."Eligible",
                l."CurrentPhotoId", l."CurrentPhotoRevision", e."Id" AS "EmbeddingId",
                e."Vector", e."ModelVersion", e."PreprocessingVersion"
            FROM "SearchListings" l
            LEFT JOIN "ImageEmbeddings" e ON e."ListingId" = l."Id"
                AND e."PhotoId" = l."CurrentPhotoId" AND e."PhotoRevision" = l."CurrentPhotoRevision"
                AND e."ModelVersion" = @model
                AND e."PreprocessingVersion" = @preprocessing
            WHERE l."Id" = @listing_id
        ), distances AS (
            SELECT candidate."Id" AS "ListingId", candidate."SourceRevision" AS "ListingRevision",
                candidate."CurrentPhotoId" AS "PhotoId", candidate."CurrentPhotoRevision" AS "PhotoRevision",
                CASE WHEN cardinality(e."Vector") = cardinality(s."Vector")
                    THEN e."Vector"::vector <=> s."Vector"::vector END AS "Distance"
            FROM source s
            JOIN "SearchListings" candidate ON candidate."Eligible" AND candidate."AuthorId" <> s."AuthorId"
                AND candidate."Type" = CASE WHEN s."Type" = 'Lost' THEN 'Found' ELSE 'Lost' END
            JOIN "ImageEmbeddings" e ON e."ListingId" = candidate."Id"
                AND e."PhotoId" = candidate."CurrentPhotoId" AND e."PhotoRevision" = candidate."CurrentPhotoRevision"
                AND e."ModelVersion" = s."ModelVersion" AND e."PreprocessingVersion" = s."PreprocessingVersion"
            WHERE s."Eligible" AND s."SourceRevision" = @source_revision AND s."EmbeddingId" IS NOT NULL
                AND (NOT @has_cursor OR (s."EmbeddingId" = @cursor_embedding
                    AND s."SourceRevision" = @cursor_revision))
                AND CASE WHEN s."Type" = 'Lost'
                    THEN candidate."OccurredOn" - s."OccurredOn"
                    ELSE s."OccurredOn" - candidate."OccurredOn" END >= @minimum_date_difference
        ), page AS (
            SELECT * FROM distances
            WHERE "Distance" IS NOT NULL AND (NOT @has_cursor
                OR ("Distance", "ListingId") > (@cursor_distance, @cursor_candidate))
            ORDER BY "Distance", "ListingId"
            LIMIT @page_limit
        )
        SELECT s."SourceRevision", s."Eligible", s."CurrentPhotoId", s."CurrentPhotoRevision", s."EmbeddingId",
            p."ListingId", p."ListingRevision", p."PhotoId", p."PhotoRevision", p."Distance"
        FROM (VALUES (1)) AS seed(n)
        LEFT JOIN source s ON TRUE
        LEFT JOIN page p ON TRUE
        ORDER BY p."Distance", p."ListingId"
        """;

    public async Task<VisualSearchPage> SearchAsync(Guid listingId, int expectedSourceRevision, int pageSize,
        VisualSearchCursor? cursor, CancellationToken cancellationToken)
    {
        List<SearchRow> rows = await context.Database.SqlQueryRaw<SearchRow>(SearchQuery,
            new NpgsqlParameter<string>("model", options.EmbeddingVersion.ModelVersion),
            new NpgsqlParameter<string>("preprocessing", options.EmbeddingVersion.PreprocessingVersion),
            new NpgsqlParameter<Guid>("listing_id", listingId),
            new NpgsqlParameter<int>("source_revision", expectedSourceRevision),
            new NpgsqlParameter<bool>("has_cursor", cursor is not null),
            new NpgsqlParameter<Guid>("cursor_embedding", cursor?.SourceEmbeddingId ?? Guid.Empty),
            new NpgsqlParameter<int>("cursor_revision", cursor?.SourceRevision ?? 0),
            new NpgsqlParameter<int>("minimum_date_difference", -options.FoundBeforeLostToleranceDays),
            new NpgsqlParameter<double>("cursor_distance", cursor?.Distance ?? 0d),
            new NpgsqlParameter<Guid>("cursor_candidate", cursor?.CandidateId ?? Guid.Empty),
            new NpgsqlParameter<int>("page_limit", pageSize + 1)).ToListAsync(cancellationToken);

        SearchRow source = rows[0];
        return new VisualSearchPage(source.SourceRevision, source.Eligible.GetValueOrDefault(), source.CurrentPhotoId,
            source.CurrentPhotoRevision, source.EmbeddingId,
            [.. rows.Where(row => row.ListingId.HasValue).Select(row => new VisualSearchHit(row.ListingId!.Value,
                row.ListingRevision!.Value, row.PhotoId!.Value, row.PhotoRevision!.Value, row.Distance!.Value))]);
    }

    private sealed class SearchRow
    {
        public int? SourceRevision
        {
            get; init;
        }

        public bool? Eligible
        {
            get; init;
        }

        public Guid? CurrentPhotoId
        {
            get; init;
        }

        public int? CurrentPhotoRevision
        {
            get; init;
        }

        public Guid? EmbeddingId
        {
            get; init;
        }

        public Guid? ListingId
        {
            get; init;
        }

        public int? ListingRevision
        {
            get; init;
        }

        public Guid? PhotoId
        {
            get; init;
        }

        public int? PhotoRevision
        {
            get; init;
        }

        public double? Distance
        {
            get; init;
        }
    }
}
