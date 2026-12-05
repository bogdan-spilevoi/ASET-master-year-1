-- Select by text before comparing images. One lookahead row signals another window.
text_window AS MATERIALIZED (
    SELECT * FROM text_candidates
    ORDER BY "TextSimilarity" DESC, "Id"
    OFFSET @batch_offset LIMIT @lookahead
),
batch AS MATERIALIZED (
    SELECT w.*, ((row_number() OVER (ORDER BY "TextSimilarity" DESC, "Id") - 1) / @batch_size)::int AS "Batch"
    FROM text_window w
    ORDER BY "TextSimilarity" DESC, "Id"
    LIMIT @window_size
),

