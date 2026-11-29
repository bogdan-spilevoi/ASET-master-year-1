# Historical category-first owner suggestions

This report captures the hard-filter experiment. The later visual ranker searched across categories and gave shared keys a small bonus. The measurements below
apply to the earlier implementation. [Current ranking rules](MATCHING_TEXT_FIRST.md)

Matching projects the normalized catalog keys supplied by Listings. Specific owner-confirmed
keys take precedence. Broad keys can be refined by an unambiguous, recognized Qwen object
type for that exact photo revision. The GIN index supports overlap on eligible current
projections. No eligible overlap gives an empty feed.

Matching uses cosine distance for all same-category compatible vectors. The optional label
bonus defaults to 0.02. It applies only to an inclusive shortlist whose members can beat the
last guaranteed page candidate. On continuation, its anchor rows are guaranteed to clear the
old cursor even with the maximum bonus. Labels are neutral when missing, uncertain, stale,
or associated with an original whose crop is active. Similarity displayed to the owner
remains raw cosine similarity.

Listings returns three reviewable results per page, rechecks authoritative state, and refills
after filtering. A category, crop, or ranking-setting change invalidates the old source
cursor. Start again without a cursor. Apply the `CanonicalPhotoCategories` migration before
restarting Matching. Set `Matching__VisualLabelMaximumBonus=0` on Matching for same-category
visual-only ranking.

## Controlled photo comparison

The disposable comparison reused all 32 stored DINOv3 embeddings. Catalog assignments
came from the visible object family of each individual photo. Toy cars have both
`toy car` and `scale model`. Two mug photos start with the broad `drinkware` key.
The Found stapler was deliberately assigned `kitchen utensil`, while the Lost stapler
kept `stapler`. The wooden-ornament control has no stored traits. Qwen independently
generated output for all 32 photos with the current model and prompt. The evaluation
loaded 31 of those outputs and withheld the wooden-ornament control's label.
Titles, filenames and fixture truth contributed zero to scoring. Object identity was
used after ranking to count the correct physical pairs. The temporary PostgreSQL data
and category overrides were rolled back.

| Configuration | Lost → Found survives / first / top 3 | Found → Lost survives / first / top 3 | Local first-page SQL p50/p95 |
|---|---:|---:|---:|
| A. Global visual-only | 10/10, 9/10, 10/10 | 10/10, 9/10, 10/10 | 1.66 / 3.45 ms |
| B. Category visual-only | 9/10, 8/10, 9/10 | 9/10, 8/10, 9/10 | 1.07 / 2.32 ms |
| C. Category hybrid, cap 0.02 | 9/10, 8/10, 9/10 | 9/10, 8/10, 9/10 | 1.86 / 3.46 ms |

**The category gate removed the real gray-stapler match in both directions.**
The deliberately miscategorized Found photo could not overlap the correct Lost
`stapler` key. The first-place total fell from the reproduced **18/20** baseline to
**16/20**. Both remaining runner-up matches stayed second. In an earlier partial-label
pilot, the tulip mug was also excluded in both directions while its Lost photo still
had only `drinkware`. That pair survived once Qwen identified the Lost photo as `mug`.

There were **no label-induced order changes** in the complete demo. Four hits received
a 0.02 boost. They were the correct red-cola-can pair in both directions and the
incorrect pairing of that Found can with the unmatched Lost red can in both directions.
Shared brand text remained possible evidence for two different items.
Category filtering left **five of twelve unmatched controls empty**. The other seven
received the suggestions below.

| Unmatched source | Global visual first page | Category visual and hybrid first page |
|---|---|---|
| `lost-008` | found-006, found-015, found-042 | found-006, found-015 |
| `lost-043` | found-059, found-045, found-016 | found-059, found-045, found-016 |
| `lost-093` | found-062, found-049, found-029 | found-062, found-049 |
| `lost-078` | found-042, found-038, found-006 | found-042, found-038 |
| `lost-094` | found-038, found-042, found-006 | none |
| `lost-083` | found-038, found-006, found-059 | none |
| `found-015` | lost-008, lost-006, lost-074 | lost-008, lost-006 |
| `found-045` | lost-059, lost-043, lost-016 | lost-059, lost-043, lost-016 |
| `found-029` | lost-093, lost-049, lost-062 | none |
| `found-038` | lost-006, lost-078, lost-042 | lost-078, lost-042 |
| `found-014` | lost-074, lost-083, lost-078 | none |
| `found-012` | lost-094, lost-059, lost-043 | none |

A separate holdout used six previously unused COIL-100 photographs of three different
physical mugs at 0° and 45°. All six had real DINOv3 vectors and independent Qwen outputs.
The cap was fixed before the demo and reused unchanged. All modes ranked the correct
mug first in **3/3 Lost** and **3/3 Found** queries. Labels changed no order. The holdout
checks this small sample and cannot establish a retrieval improvement. [COIL-100 source](https://www.cs.columbia.edu/CAVE/software/softlib/coil-100.php)

## Database and HTTP benchmark

```sh
SMARTLOST_SEARCH_BENCHMARK=1 SMARTLOST_SEARCH_LABEL_BENCHMARK=1 dotnet test \
  tests/Matching/SmartLost.MatchingService.IntegrationTests -c Release --no-build \
  --filter FullyQualifiedName~BenchmarkExactSearch --logger 'console;verbosity=detailed'
```

Both fixtures contain 10,000 eligible opposite-side rows with compatible 1,024-dimensional
vectors before filtering. The selective query passes 500 rows to distance evaluation and
the large category passes all 10,000. The plans use the partial category GIN index and the
exact-photo embedding index. All cases returned the same three IDs as the exhaustive
reference. First reads return ranks 1–3 and reads after 100 leading dismissals return 101–103.

| Category | Owner request | HTTP p50/p95 optimized | HTTP p50/p95 exhaustive | Vectors per Matching call | Indexed label rows optimized | Indexed label rows exhaustive | Matching + Listings commands |
|---|---|---:|---:|---:|---:|---:|---:|
| 500 of 10,000 | First | 13.86 / 15.14 ms | 14.85 / 15.77 ms | 500 | 211 | 502 | 1 + 2 |
| 500 of 10,000 | 100 dismissed | 25.90 / 27.85 ms | 28.64 / 35.78 ms | 500 + 500 | 211 + 495 | 502 + 495 | 2 + 3 |
| 10,000 of 10,000 | First | 103.45 / 106.34 ms | 161.28 / 163.21 ms | 10,000 | 211 | 10,002 | 1 + 2 |
| 10,000 of 10,000 | 100 dismissed | 208.19 / 214.48 ms | 321.91 / 326.76 ms | 10,000 + 10,000 | 211 + 504 | 10,002 + 9,995 | 2 + 3 |

The row counts come from `EXPLAIN (ANALYZE, BUFFERS)`. Indexed label rows count the
physical rows returned by the trait index nodes, including repeated source reads.
Vector counts count compatible rows passed to the cosine expression in each query.
The workload used PostgreSQL 16.16 with pgvector 0.8.7, Docker, and Apple M4 hardware.
Each HTTP scenario had five warmups and twenty timed requests. The table uses the
final Release rerun. Earlier runs had higher and more variable latency. An earlier
run measured 98.25 ms optimized versus 65.80 ms exhaustive at p95 in the selective
100-dismissal case. Both modes made zero model calls while browsing.

## Local verification

Before reducing the public page size, seven PostgreSQL category, projection, and migration
tests passed, followed by nine focused category and hybrid ranking tests. The hybrid tests
compared paginated results with exhaustive scoring in both directions. The later owner-feed
tests covered a candidate crossing the three-result boundary, tied scores, dismissal refills,
new publications, and stale source cursors. All four service and shared-library unit suites
passed with Coverlet collection (486 tests). The Listings integration suite passed (14 tests).
The final Matching integration rerun passed all 44 tests with PostgreSQL, pgvector, and
RabbitMQ, including traits completion racing the first projection. A previous run lost its
RabbitMQ connections during the snapshot consumer tests. The Release solution build and
format verification passed. The opt-in benchmark also passed on the final build.
