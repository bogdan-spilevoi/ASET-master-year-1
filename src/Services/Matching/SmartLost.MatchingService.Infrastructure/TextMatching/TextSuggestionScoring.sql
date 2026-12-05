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
