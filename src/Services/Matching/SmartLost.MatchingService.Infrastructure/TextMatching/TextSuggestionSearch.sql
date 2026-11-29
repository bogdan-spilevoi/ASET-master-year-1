-- The shared representations CTE supplies the active crop or the whole-photo vector.
-- Keep source metadata even when there is no candidate or the source is still being prepared.
source AS MATERIALIZED (
    SELECT l."Id", l."SourceRevision", l."Eligible", l."Type", l."AuthorId", l."OccurredOn",
        l."CurrentPhotoId", l."CurrentPhotoRevision", doc."Fingerprint", corpus."DocumentCount",
        corpus."Version" AS "CorpusVersion", img."Id" AS "EmbeddingId", img."Vector" AS "ImageVector",
        img."Id" IS NULL AND EXISTS (
            SELECT 1 FROM "EmbeddingPreparationTasks" task
            WHERE task."ListingId" = l."Id"
                AND task."PhotoId" = l."CurrentPhotoId"
                AND task."PhotoRevision" = l."CurrentPhotoRevision"
                AND task."ModelVersion" = @model AND task."PreprocessingVersion" = @preprocessing
                AND task."IsPublicationWork" AND task."State" = 'Failed'
        ) AS "ImageFailed"
    FROM "SearchListings" l
    CROSS JOIN "LexicalCorpus" corpus
    LEFT JOIN "LexicalDocuments" doc ON doc."ListingId" = l."Id"
    LEFT JOIN LATERAL (
        SELECT img."Id", img."Vector" FROM representations img
        WHERE img."ListingId" = l."Id"
            AND img."PhotoId" = l."CurrentPhotoId"
            AND img."PhotoRevision" = l."CurrentPhotoRevision"
        LIMIT 1
    ) img ON TRUE
    WHERE l."Id" = @listing_id
),
ready_source AS MATERIALIZED (
    SELECT * FROM source s
    WHERE s."Eligible" AND s."SourceRevision" = @source_revision
        AND s."EmbeddingId" IS NOT NULL AND s."Fingerprint" IS NOT NULL
        AND (NOT @has_cursor OR (s."EmbeddingId" = @cursor_embedding AND s."Fingerprint" = @cursor_fingerprint
            AND s."CorpusVersion" = @cursor_corpus))
),

-- Weight the source terms once and look up candidates through the inverted index.
source_terms AS MATERIALIZED (
    SELECT p."Term", (1 + ln(p."Frequency"::double precision))
        * (1 + ln((s."DocumentCount" + 1.0)::double precision / (df."DocumentCount" + 1))) AS weight
    FROM ready_source s
    JOIN "LexicalPostings" p ON p."ListingId" = s."Id"
    JOIN "LexicalDocumentFrequency" df ON df."Term" = p."Term"
),
source_norm AS (
    SELECT sum(weight * weight ORDER BY "Term") AS squared FROM source_terms
),
overlap AS MATERIALIZED (
    SELECT DISTINCT p."ListingId"
    FROM source_terms st
    JOIN "LexicalPostings" p ON p."Term" = st."Term"
),
eligible AS MATERIALIZED (
    SELECT l."Id", l."SourceRevision", l."CurrentPhotoId", l."CurrentPhotoRevision"
    FROM ready_source s
    JOIN "SearchListings" l ON l."Eligible" AND l."CurrentPhotoId" IS NOT NULL AND l."AuthorId" <> s."AuthorId"
        AND l."Type" = CASE s."Type" WHEN 'Lost' THEN 'Found' ELSE 'Lost' END
        AND l."OccurredOn" >= CASE s."Type" WHEN 'Lost' THEN s."OccurredOn" - @days ELSE '-infinity'::date END
        AND l."OccurredOn" <= CASE s."Type" WHEN 'Found' THEN s."OccurredOn" + @days ELSE 'infinity'::date END
    JOIN overlap o ON o."ListingId" = l."Id"
    JOIN LATERAL (
        SELECT cardinality(img."Vector") AS dimensions FROM representations img
        WHERE img."ListingId" = l."Id"
            AND img."PhotoId" = l."CurrentPhotoId"
            AND img."PhotoRevision" = l."CurrentPhotoRevision"
        LIMIT 1
    ) ready ON ready.dimensions = cardinality(s."ImageVector")
),

-- Use all candidate terms for the norm. Only shared terms contribute to the dot product.
candidate_weights AS (
    SELECT e."Id", p."Term", st.weight AS source_weight, (1 + ln(p."Frequency"::double precision))
        * (1 + ln((s."DocumentCount" + 1.0)::double precision / (df."DocumentCount" + 1))) AS weight
    FROM eligible e CROSS JOIN ready_source s
    JOIN "LexicalPostings" p ON p."ListingId" = e."Id"
    JOIN "LexicalDocumentFrequency" df ON df."Term" = p."Term"
    LEFT JOIN source_terms st ON st."Term" = p."Term"
),
scores AS (
    SELECT "Id", sum(source_weight * weight ORDER BY "Term") AS dot,
        sum(weight * weight ORDER BY "Term") AS squared
    FROM candidate_weights
    GROUP BY "Id"
),

-- Select by text before comparing images. One lookahead row signals another window.
text_window AS MATERIALIZED (
    SELECT e.*, least(1.0, score.dot / sqrt(score.squared * sn.squared)) AS "TextSimilarity"
    FROM eligible e
    JOIN scores score ON score."Id" = e."Id"
    CROSS JOIN source_norm sn
    ORDER BY "TextSimilarity" DESC, e."Id"
    OFFSET @batch_offset LIMIT @lookahead
),
batch AS MATERIALIZED (
    SELECT w.*, ((row_number() OVER (ORDER BY "TextSimilarity" DESC, "Id") - 1) / @batch_size)::int AS "Batch"
    FROM text_window w
    ORDER BY "TextSimilarity" DESC, "Id"
    LIMIT @window_size
),

-- Rerank within each text batch so the continuation can resume in the same order.
visual AS MATERIALIZED (
    SELECT b.*, 1 - (img."Vector"::vector <=> s."ImageVector"::vector) AS "VisualSimilarity"
    FROM batch b CROSS JOIN source s
    CROSS JOIN LATERAL (
        SELECT img."Vector" FROM representations img
        WHERE img."ListingId" = b."Id"
            AND img."PhotoId" = b."CurrentPhotoId"
            AND img."PhotoRevision" = b."CurrentPhotoRevision"
        LIMIT 1
    ) img
),
final AS (
    SELECT v.*, v."TextSimilarity" * @text_weight + v."VisualSimilarity" * @visual_weight AS "MatchScore"
    FROM visual v
)
SELECT s."SourceRevision", s."Eligible", s."CurrentPhotoId", s."CurrentPhotoRevision", s."EmbeddingId",
    s."Fingerprint", s."CorpusVersion", s."ImageFailed", (SELECT count(*) > @window_size FROM text_window) AS "MoreText",
    f."Id" AS "ListingId", f."SourceRevision" AS "ListingRevision", f."CurrentPhotoId" AS "PhotoId",
    f."CurrentPhotoRevision" AS "PhotoRevision", f."VisualSimilarity", f."MatchScore"
FROM (VALUES (1)) AS seed(n)
LEFT JOIN source s ON TRUE
LEFT JOIN final f ON TRUE
ORDER BY f."Batch", f."MatchScore" DESC, f."Id"
