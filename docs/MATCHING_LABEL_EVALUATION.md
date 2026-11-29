# Historical global label tie-breaker

The [category-first evaluation](MATCHING_CATEGORY_EVALUATION.md) covers a later experiment.
See the [current ranking rules](MATCHING_TEXT_FIRST.md).

The production owner feed still uses exact DINOv3 cosine ranking by default. Matching
can subtract a small bonus from a candidate's cosine distance when both exact current
original photos have successful, unambiguous Qwen evidence. The UUID breaks ties.
The API always reports raw cosine similarity.

| Shared evidence | Bonus |
|---|---:|
| Specific legible text | Configured maximum |
| Distinctive marking phrase | Half the configured maximum |
| Broad traits, conflicting or missing evidence, or an active crop | 0 |

The comparison uses case- and whitespace-normalized exact observations from `visibleText`
and `distinctiveFeatures` in the stored Web JSON. Qwen's wire JSON uses `visible_text` and
`distinctive_features`. Each photo must have one object and an empty `uncertainties` array.
Observations never stack. Generic colours, object types, listing titles, and category values
provide no boost. A label-ready original and a confirmed crop are different representations.
Until the pipeline can attribute a label to a crop, the crop falls back to visual distance.
If the source has no evidence, PostgreSQL skips extracting candidate evidence.

Enable a trial with `Matching__VisualLabelMaximumBonus=0.02` in the Matching API process
or set `Matching:VisualLabelMaximumBonus` in appsettings and restart Matching. In local Kind,
edit the Matching ConfigMap and run `./k8s.sh deploy matching`. Restore visual-only ranking
with 0. Request the existing draft traits operation before publishing to supply labels.
Values above 0.05 are rejected at startup. Use one value across all Matching replicas.
Version 1 cursors retain their exact visual ordering and work with cap 0. Version 2 cursors
bind the assisted ordering and cap. A cap mismatch returns 409 and the client restarts
without its old cursor.

## Controlled photo evaluation

The local demo has 32 photos of 22 physical objects. Ten objects have one Lost and one Found
photo. The other 12 are unmatched controls. Labels were extracted independently from each
photo using the existing Qwen ONNX CLI. The comparison used the same DINOv3 embeddings for
both runs and the production PostgreSQL ranking statements against transaction-scoped
copies of the fixture. Labels, vectors and listing eligibility were the ranking inputs.
Ground truth was used to score retrieval results after ranking.

| Direction | Visual-only top 1 / top 10 | Assisted top 1 / top 10 at 0.02 |
|---|---:|---:|
| Lost to Found | 9/10 / 10/10 | 9/10 / 10/10 |
| Found to Lost | 9/10 / 10/10 | 9/10 / 10/10 |

All 18 original first places stayed first. The tulip mug and the yellow toy car stayed
second. Qwen gave the two mug photos broad floral or handle traits and the car photos
lacked shared distinctive evidence. The first-page order stayed identical for all
32 searches. None of the 12 unmatched controls moved up, and none changed its top result.
Four result entries received a bonus. Two were the correct cola-can pair in opposite
directions and two were the same incorrect can pair in opposite directions.
Qwen read the same brand text for two distinct cans. The extra weight left their
positions unchanged in this fixture.

Qwen produced successful labels for **30 of 32** photos. Two CLI processes exited with
errors at teardown, so their outputs were excluded. Of the 30 usable outputs, 25 had
exactly one object with no reported uncertainty and eight had qualifying evidence.
The offline first-page SQL comparison ran four measured passes after one warmup,
128 requests per mode, including query execution and JSON result collection. It measured
**1.06 / 1.87 ms p50/p95** visual-only and **1.34 / 3.04 ms** assisted. This controlled
comparison used local Qwen ONNX CPU inference and the 32 real DINOv3 embeddings already
stored in the local PostgreSQL database. Keep the option at 0 pending a fresh-photo evaluation.

## Database and HTTP measurements

Run the opt-in comparison from the repository root with a Docker engine.

```sh
dotnet build Aset.slnx --configuration Release --warnaserror
SMARTLOST_SEARCH_BENCHMARK=1 SMARTLOST_SEARCH_LABEL_BENCHMARK=1 dotnet test tests/Matching/SmartLost.MatchingService.IntegrationTests \
  --configuration Release --no-build --filter FullyQualifiedName~BenchmarkExactSearch \
  --logger 'console;verbosity=detailed'
```

The benchmark uses 10,000 deterministic 1,024-dimensional vectors, saved traits for every
photo, five warmups and 20 samples per configuration. Its HTTP timings go through both
ASP.NET Core hosts. The PostgreSQL query plans appear in the console under `PLAN`.

| Mode | Owner HTTP p50 / p95 | SQL p50 / p95 | Matching + Listings commands |
|---|---:|---:|---:|
| Visual-only | 234.76 / 361.55 ms | 229.99 / 357.61 ms | 1 + 2 |
| Assisted, cap 0.02 | 221.65 / 292.30 ms | 216.88 / 288.67 ms | 1 + 2 |

The local run used Apple M4, PostgreSQL 16.16 and pgvector 0.8.7. The two modes
returned identical IDs in this benchmark. The visual-only plan used the original
distance ordering without a traits read. The assisted plan materialized each eligible
distance once and used a hash full join with the set of awarded bonuses before the
bounded sort. The final `EXPLAIN (ANALYZE, BUFFERS)` runs took 223.37 ms and 208.53 ms
respectively. These measurements describe the synthetic fixture and local database.
The offline photo run measured a small latency increase with assistance.

## Local verification

The Release build passed with warnings as errors, and the repository formatting check
passed. Matching passed 151 unit tests, Listings passed 101 unit tests, and Matching
passed 39 Docker integration tests, plus the separate opt-in benchmark. The focused
pgvector tests cover both directions, the bonus cap, the original photo revision,
missing and ambiguous evidence, active-crop fallback, and whole-page walks after
dismissals. Cursor tests cover configuration changes. The enabled paging and
benchmark tests recorded zero AI calls while browsing. The live Kind API continued
to use its existing configuration during the offline evaluation.
