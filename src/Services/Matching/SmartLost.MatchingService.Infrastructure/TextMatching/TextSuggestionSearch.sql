SELECT s."SourceRevision", s."Eligible", s."CurrentPhotoId", s."CurrentPhotoRevision", s."EmbeddingId",
    s."Fingerprint", s."CorpusVersion", s."ImageFailed", (SELECT count(*) > @window_size FROM text_window) AS "MoreText",
    f."Id" AS "ListingId", f."SourceRevision" AS "ListingRevision", f."CurrentPhotoId" AS "PhotoId",
    f."CurrentPhotoRevision" AS "PhotoRevision", f."VisualSimilarity", f."MatchScore"
FROM (VALUES (1)) AS seed(n)
LEFT JOIN source s ON TRUE
LEFT JOIN final f ON TRUE
ORDER BY f."Batch", f."MatchScore" DESC, f."Id"
