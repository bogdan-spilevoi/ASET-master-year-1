using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Services;

namespace SmartLost.MatchingService.Infrastructure.Persistence.Repositories;

public sealed class VisualSuggestionSearch(MatchingDbContext context, MatchingOptions options) : IVisualSuggestionSearch
{
    // A single PostgreSQL statement uses one snapshot for status, ranking and cursor validation.
    internal const string RepresentationCtes = """
        WITH active_crops AS NOT MATERIALIZED (
            SELECT selection."ListingId", selection."PhotoId", selection."PhotoRevision", job."RepresentationId" AS "Id",
                job."Vector", job."ModelVersion", job."PreprocessingVersion"
            FROM "PhotoFocusSelections" selection
            JOIN "PhotoFocusJobs" job ON job."Id" = selection."ActiveCropId"
                AND job."ListingId" = selection."ListingId" AND job."PhotoId" = selection."PhotoId"
                AND job."PhotoRevision" = selection."PhotoRevision"
            WHERE job."State" = 'Ready' AND job."ModelVersion" = @model AND job."PreprocessingVersion" = @preprocessing
        ), representations AS NOT MATERIALIZED (
            SELECT * FROM active_crops
            UNION ALL
            SELECT full_photo."ListingId", full_photo."PhotoId", full_photo."PhotoRevision", full_photo."Id",
                full_photo."Vector", full_photo."ModelVersion", full_photo."PreprocessingVersion"
            FROM "ImageEmbeddings" full_photo
            WHERE full_photo."ModelVersion" = @model AND full_photo."PreprocessingVersion" = @preprocessing
                AND NOT EXISTS (SELECT 1 FROM active_crops crop WHERE crop."ListingId" = full_photo."ListingId"
                    AND crop."PhotoId" = full_photo."PhotoId" AND crop."PhotoRevision" = full_photo."PhotoRevision")
        )
        """;

    private const string Sources = RepresentationCtes + """

        , source AS (
            SELECT l."Id", l."SourceRevision", l."Type", l."AuthorId", l."OccurredOn", l."Eligible",
                l."CurrentPhotoId", l."CurrentPhotoRevision", l."CanonicalCategoryKeys",
                md5(l."CanonicalCategoryKeys"::text)::uuid AS "CategoryStamp", e."Id" AS "EmbeddingId",
                e."Vector", e."ModelVersion", e."PreprocessingVersion",
                e."Id" IS NULL AND EXISTS (
                    SELECT 1 FROM "EmbeddingPreparationTasks" t
                    WHERE t."ListingId" = l."Id" AND t."PhotoId" = l."CurrentPhotoId"
                        AND t."PhotoRevision" = l."CurrentPhotoRevision" AND t."IsPublicationWork"
                        AND t."ModelVersion" = @model AND t."PreprocessingVersion" = @preprocessing AND t."State" = 'Failed'
                ) AS "PreparationFailed"
            FROM "SearchListings" l
            LEFT JOIN representations e ON e."ListingId" = l."Id"
                AND e."PhotoId" = l."CurrentPhotoId" AND e."PhotoRevision" = l."CurrentPhotoRevision"
                AND e."ModelVersion" = @model
                AND e."PreprocessingVersion" = @preprocessing
            WHERE l."Id" = @listing_id
        ), candidate_pool AS MATERIALIZED (
            SELECT candidate."Id", candidate."SourceRevision", candidate."CurrentPhotoId", candidate."CurrentPhotoRevision",
                CASE WHEN candidate."CanonicalCategoryKeys" && s."CanonicalCategoryKeys" THEN @category_bonus ELSE 0 END AS "CategoryBonus"
            FROM source s
            JOIN "SearchListings" candidate ON candidate."Eligible" AND candidate."AuthorId" <> s."AuthorId"
                AND candidate."Type" = CASE WHEN s."Type" = 'Lost' THEN 'Found' ELSE 'Lost' END
            WHERE s."Eligible" AND s."SourceRevision" = @source_revision AND s."EmbeddingId" IS NOT NULL
                AND (NOT @has_cursor OR (s."EmbeddingId" = @cursor_embedding
                    AND s."SourceRevision" = @cursor_revision AND s."CategoryStamp" = @cursor_category))
                AND CASE WHEN s."Type" = 'Lost'
                    THEN candidate."OccurredOn" - s."OccurredOn"
                    ELSE s."OccurredOn" - candidate."OccurredOn" END >= @minimum_date_difference
        )
        """;
    private const string Distances = """
        (
            SELECT candidate."Id" AS "ListingId", candidate."SourceRevision" AS "ListingRevision",
                candidate."CurrentPhotoId" AS "PhotoId", candidate."CurrentPhotoRevision" AS "PhotoRevision", candidate."CategoryBonus",
                CASE WHEN cardinality(e."Vector") = cardinality(s."Vector")
                    THEN e."Vector"::vector <=> s."Vector"::vector END AS "Distance"
            FROM source s
            CROSS JOIN candidate_pool candidate
            CROSS JOIN LATERAL (
                SELECT e."Vector" FROM representations e
                WHERE e."ListingId" = candidate."Id" AND e."PhotoId" = candidate."CurrentPhotoId"
                    AND e."PhotoRevision" = candidate."CurrentPhotoRevision"
                    AND e."ModelVersion" = s."ModelVersion" AND e."PreprocessingVersion" = s."PreprocessingVersion"
                LIMIT 1
            ) e
        )
        """;
    // Materialize the raw distance once for both the returned similarity and the adjusted rank.
    private const string VisualOnly = Sources + ", distances AS MATERIALIZED " + Distances + """
        , ranked AS (SELECT *, "Distance" - "CategoryBonus" AS "RankDistance" FROM distances)
        """;
    private const string LabelAssisted = Sources + ", distances AS MATERIALIZED " + Distances + VisualSuggestionLabelSql.Ranking;
    private const string Page = """
        , page AS (
            SELECT * FROM ranked
            WHERE "Distance" IS NOT NULL AND (NOT @has_cursor
                OR ("RankDistance", "ListingId") > (@cursor_distance, @cursor_candidate))
            ORDER BY "RankDistance", "ListingId"
            LIMIT @page_limit
        )
        SELECT s."SourceRevision", s."Eligible", s."CurrentPhotoId", s."CurrentPhotoRevision", s."EmbeddingId", s."PreparationFailed", s."CategoryStamp",
            p."ListingId", p."ListingRevision", p."PhotoId", p."PhotoRevision", p."Distance", p."RankDistance"
        FROM (VALUES (1)) AS seed(n)
        LEFT JOIN source s ON TRUE
        LEFT JOIN page p ON TRUE
        ORDER BY p."RankDistance", p."ListingId"
        """;

    public async Task<VisualSearchPage> SearchAsync(Guid listingId, int expectedSourceRevision, int pageSize,
        VisualSearchCursor? cursor, CancellationToken cancellationToken)
    {
        string sql = RankingSql(options) + Page;
        List<SearchRow> rows = await context.Database.SqlQueryRaw<SearchRow>(sql,
        [
            .. RankingParameters(options, listingId, expectedSourceRevision, pageSize + 1, cursor),
            new NpgsqlParameter<Guid>("cursor_candidate", cursor?.CandidateId ?? Guid.Empty)
        ]).ToListAsync(cancellationToken);

        SearchRow source = rows[0];
        return new VisualSearchPage(source.SourceRevision, source.Eligible.GetValueOrDefault(), source.CurrentPhotoId,
            source.CurrentPhotoRevision, source.EmbeddingId,
            [.. rows.Where(row => row.ListingId.HasValue).Select(row => new VisualSearchHit(row.ListingId!.Value,
                row.ListingRevision!.Value, row.PhotoId!.Value, row.PhotoRevision!.Value, row.Distance!.Value)
            {
                RankDistance = row.RankDistance!.Value
            })],
            source.PreparationFailed.GetValueOrDefault(), source.CategoryStamp);
    }

    internal static string RankingSql(MatchingOptions options)
    {
        return options.VisualLabelMaximumBonus > 0 ? LabelAssisted : VisualOnly;
    }

    internal static NpgsqlParameter[] RankingParameters(MatchingOptions options, Guid listingId, int expectedSourceRevision,
        int pageLimit, VisualSearchCursor? cursor)
    {
        return
        [
            new NpgsqlParameter<int>("trait_kind", (int)DraftAnalysisKind.Traits),
            new NpgsqlParameter<double>("label_bonus", options.VisualLabelMaximumBonus),
            new NpgsqlParameter<double>("category_bonus", MatchingOptions.VisualCategoryBonus),
            new NpgsqlParameter<string>("model", options.EmbeddingVersion.ModelVersion),
            new NpgsqlParameter<string>("preprocessing", options.EmbeddingVersion.PreprocessingVersion),
            new NpgsqlParameter<Guid>("listing_id", listingId),
            new NpgsqlParameter<int>("source_revision", expectedSourceRevision),
            new NpgsqlParameter<bool>("has_cursor", cursor is not null),
            new NpgsqlParameter<Guid>("cursor_embedding", cursor?.SourceEmbeddingId ?? Guid.Empty),
            new NpgsqlParameter<Guid>("cursor_category", cursor?.CategoryStamp ?? Guid.Empty),
            new NpgsqlParameter<int>("cursor_revision", cursor?.SourceRevision ?? 0),
            new NpgsqlParameter<int>("minimum_date_difference", -options.FoundBeforeLostToleranceDays),
            new NpgsqlParameter<double>("cursor_distance", cursor?.Distance ?? 0d),
            new NpgsqlParameter<int>("page_limit", pageLimit)
        ];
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

        public Guid? CategoryStamp
        {
            get; init;
        }

        public Guid? EmbeddingId
        {
            get; init;
        }

        public bool? PreparationFailed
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

        public double? RankDistance
        {
            get; init;
        }

        public double? Distance
        {
            get; init;
        }
    }
}
