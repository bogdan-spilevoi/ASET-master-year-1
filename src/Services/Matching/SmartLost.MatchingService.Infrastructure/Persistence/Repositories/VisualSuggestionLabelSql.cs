namespace SmartLost.MatchingService.Infrastructure.Persistence.Repositories;

internal static class VisualSuggestionLabelSql
{
    // Only full photos with one confidently identified object can borrow draft traits.
    // A current active crop has no attributable trait result in the existing pipeline.
    // The full join permits a hash or merge even when the vector join estimates one row.
    // The materialized page input keeps that plan; the page filters out rows without a distance.
    internal const string Ranking = """
        , trait_results AS NOT MATERIALIZED (
            SELECT a."ListingId", a."PhotoId", a."PhotoRevision", a."SuggestionsJson",
                count(*) OVER (PARTITION BY a."ListingId", a."PhotoId", a."PhotoRevision") AS copies
            FROM "PhotoAnalyses" a
            JOIN "SearchListings" l ON l."Id" = a."ListingId" AND l."Eligible"
                AND l."CurrentPhotoId" = a."PhotoId" AND l."CurrentPhotoRevision" = a."PhotoRevision"
            WHERE a."Kind" = @trait_kind AND a."State" = 'Ready' AND a."ErrorCode" IS NULL
                AND a."ModelVersion" = 'qwen3-vl-4b-instruct:image-labels-v1'
                AND NOT EXISTS (
                    SELECT 1 FROM "PhotoFocusSelections" crop
                    WHERE crop."ListingId" = a."ListingId" AND crop."PhotoId" = a."PhotoId"
                        AND crop."PhotoRevision" = a."PhotoRevision" AND crop."ActiveCropId" IS NOT NULL)
        ), evidence AS NOT MATERIALIZED (
            SELECT a."ListingId",
                ARRAY(
                    SELECT DISTINCT obs.value FROM jsonb_array_elements(
                        CASE WHEN jsonb_typeof(obj.value->'visibleText') = 'array' THEN obj.value->'visibleText' ELSE '[]'::jsonb END
                    ) item
                    CROSS JOIN LATERAL (SELECT btrim(regexp_replace(lower(item.value #>> ARRAY[]::text[]), '[[:space:]]+', ' ', 'g'))) obs(value)
                    WHERE jsonb_typeof(item.value) = 'string' AND obs.value ~ '[[:alnum:]][[:alnum:]]'
                        AND obs.value !~ '^(none|null|unknown|n/a|no (visible |legible )?text|unreadable|illegible|mug|cup|car|bag|backpack|wallet|toy|red|blue|yellow|black|green|white|orange)$'
                ) AS inscriptions,
                ARRAY(
                    SELECT DISTINCT obs.value FROM jsonb_array_elements(
                        CASE WHEN jsonb_typeof(obj.value->'distinctiveFeatures') = 'array' THEN obj.value->'distinctiveFeatures' ELSE '[]'::jsonb END
                    ) item
                    CROSS JOIN LATERAL (SELECT btrim(regexp_replace(lower(item.value #>> ARRAY[]::text[]), '[[:space:]]+', ' ', 'g'))) obs(value)
                    WHERE jsonb_typeof(item.value) = 'string' AND obs.value LIKE '% %'
                        AND obs.value ~ '\m(logo|lettering|serial|sticker|scratch|dent|crack|chip|engraving|print|pattern|emblem|inscription|monogram|badge|stripe|patch)\M'
                        AND obs.value !~ '^(no|none|unknown|unreadable)\M'
                ) AS markings
            FROM trait_results a
            CROSS JOIN LATERAL (SELECT a."SuggestionsJson"->'objects'->0) obj(value)
            WHERE a.copies = 1 AND jsonb_typeof(obj.value) = 'object'
                AND CASE WHEN jsonb_typeof(a."SuggestionsJson"->'objects') = 'array'
                    THEN jsonb_array_length(a."SuggestionsJson"->'objects') = 1 ELSE FALSE END
                AND a."SuggestionsJson"->'uncertainties' = '[]'::jsonb
        ), source_evidence AS MATERIALIZED (
            SELECT * FROM evidence WHERE "ListingId" = @listing_id
                AND (cardinality(inscriptions) > 0 OR cardinality(markings) > 0)
        ), bonuses AS MATERIALIZED (
            SELECT candidate_labels."ListingId",
                CASE WHEN candidate_labels.inscriptions && source_labels.inscriptions
                    THEN @label_bonus ELSE @label_bonus * 0.5 END AS bonus
            FROM source_evidence source_labels
            CROSS JOIN evidence candidate_labels
            WHERE candidate_labels."ListingId" <> @listing_id
                AND (candidate_labels.inscriptions && source_labels.inscriptions
                    OR candidate_labels.markings && source_labels.markings)
        ), ranked AS MATERIALIZED (
            SELECT d.*, d."Distance" - coalesce(b.bonus, 0) AS "RankDistance"
            FROM distances d
            FULL JOIN bonuses b ON b."ListingId" = d."ListingId"
        )
        """;
}
