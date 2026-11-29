# Historical published suggestions performance

The [category-first evaluation](MATCHING_CATEGORY_EVALUATION.md) reports the earlier hard-filter benchmark.
See the [current ranking rules](MATCHING_TEXT_FIRST.md).

The earlier cross-category visual query evaluated all 10,000 eligible vectors in each benchmark case. It reused
each cosine distance for scoring and for the public similarity. The table compares HTTP
p95 from separate local runs of the same fixture with the saved-trait shortlist enabled.

| Candidates sharing the source category | Owner request | Earlier hard filter | Later global visual ranking |
|---|---|---:|---:|
| 500 of 10,000 | First page | 15.14 ms | 125.92 ms |
| 500 of 10,000 | After 100 dismissals | 27.85 ms | 216.53 ms |
| 10,000 of 10,000 | First page | 106.34 ms | 110.80 ms |
| 10,000 of 10,000 | After 100 dismissals | 214.48 ms | 217.49 ms |

The cross-category visual query used one Matching command and two Listings commands on the first page.
The read after 100 dismissals used two Matching commands and three Listings commands.
Both paths made zero inference calls during browsing.

## Reproduce locally

Run from the repository root with the pinned .NET SDK and a running Docker engine.

```sh
dotnet restore Aset.slnx --locked-mode
dotnet build Aset.slnx --no-restore --configuration Release --warnaserror
SMARTLOST_SEARCH_BENCHMARK=1 dotnet test tests/Matching/SmartLost.MatchingService.IntegrationTests \
  --configuration Release --no-build --no-restore --filter FullyQualifiedName~BenchmarkExactSearch \
  --logger 'console;verbosity=detailed'
dotnet test tests/Matching/SmartLost.MatchingService.IntegrationTests \
  --configuration Release --no-build --no-restore \
  --filter 'FullyQualifiedName~AuditBackfillAndOutboxCommands|FullyQualifiedName~AuditThumbnailColdAndWarmCommands|FullyQualifiedName~FullyDismissedPoolEndsOnlyAfterContinuationExhaustsIt' \
  --logger 'console;verbosity=detailed'
```

Tests use authenticated HTTP through ASP.NET Core test hosts and Testcontainers.
The ranking fixture allows five warmups and records 20 requests per case with
deterministic 1,024-dimensional embeddings. PostgreSQL 16.16 and pgvector 0.8.7
run in Docker on an Apple M4 with 16 GB RAM and macOS 27.0. SDK 10.0.401.
HTTP times include both application hosts. Database times sum completed EF command
durations within each request. EF instrumentation records reader, nonquery and scalar
commands, synchronous and asynchronous.

## Exact ranking

All latency values are p50 / p95 in ms. Counts are Matching + Listings SQL readers.

| Vectors | Scenario | HTTP before → after | Total SQL before → after | Matching SQL before → after | Listings SQL before → after | Reads before → after |
|---:|---|---:|---:|---:|---:|---:|
| 1,000 | Page one | 22.85 / 24.27 → 22.11 / 23.78 | 19.48 / 20.39 → 18.97 / 19.50 | 17.35 / 18.21 → 17.10 / 17.42 | 2.00 / 2.45 → 1.84 / 1.96 | 1+2 → 1+2 |
| 1,000 | Page two | 28.37 / 37.45 → 28.08 / 29.00 | 25.34 / 27.57 → 25.50 / 26.04 | 23.37 / 25.09 → 23.70 / 24.09 | 1.78 / 2.45 → 1.73 / 1.96 | 1+2 → 1+2 |
| 1,000 | 100 leading dismissals | 275.95 / 305.93 → 48.59 / 51.43 | 259.35 / 273.72 → 43.71 / 45.69 | 248.00 / 253.59 → 40.79 / 42.45 | 11.78 / 19.89 → 2.88 / 3.22 | 11+12 → 2+3 |
| 10,000 | Page one | 160.09 / 183.10 → 161.96 / 173.87 | 156.83 / 171.25 → 159.11 / 171.93 | 154.81 / 169.17 → 157.44 / 169.74 | 1.96 / 2.10 → 1.92 / 2.19 | 1+2 → 1+2 |
| 10,000 | Page two | 228.90 / 231.32 → 229.96 / 257.29 | 225.19 / 228.34 → 226.21 / 254.43 | 223.24 / 226.43 → 224.36 / 250.71 | 1.84 / 2.07 → 1.94 / 2.99 | 1+2 → 1+2 |
| 10,000 | 100 leading dismissals | 2434.47 / 2496.28 → 389.26 / 406.23 | 2407.57 / 2475.13 → 381.32 / 399.33 | 2394.93 / 2462.48 → 378.06 / 386.17 | 12.75 / 13.58 → 3.13 / 4.16 | 11+12 → 2+3 |

The UUIDs share the suffix `-0001-4000-8000-000000000001`. Both sizes returned
`00000001`–`0000000a` on page one, `0000000b`–`00000014` on page two, and
`00000065`–`0000006e` with 100 leading dismissals. Each benchmark request asserts
the ten IDs in order. The fixture also asserts zero Qwen and DINOv3 calls while browsing.
The separate 35-dismissal fixture returns an empty `Ready` page with a cursor, then `EndOfResults` after that continuation.
It used two Matching readers and three Listings readers, 7.23 ms in SQL and 18.00 ms
in one HTTP sample.

The 10,000-candidate page-two p95 was higher in the after run. Single-query exact
ranking still scans the eligible vectors. The captured `EXPLAIN (ANALYZE, BUFFERS)`
for page one ran in 158.17 ms (planning 0.53 ms). It returned 21 internal rows
including the lookahead. PostgreSQL evaluated 10,000 eligible candidates, made
10,001 indexed candidate-listing lookups, and recorded 163,629 shared buffer hits.
The bounded sort used a 26 kB top-N heapsort. The largest time was below that sort,
in the joins and exact distance evaluation. The command above prints the full plan.
The implementation retains the existing vector storage and indexes.

## Thumbnails

The feed read is measured separately from ten sequential thumbnail requests. The
same ten authenticated thumbnail URLs are requested again for the warm round. The fixture uses
640 × 320 PNG originals. The
baseline used one combined authorization and payload read per thumbnail on both passes.

| Scenario | Before HTTP ms | After HTTP ms | SQL commands before → after | Authorization reads before → after | Original payload reads before → after |
|---|---:|---:|---:|---:|---:|
| Feed only (one request) | 18.95 | 6.47 | 3 → 3 | — | — |
| Ten cold thumbnails (p50 / p95 per request) | 4.39 / 29.19 | 2.49 / 9.86 | 10 → 20 | 10 → 10 | 10 → 10 |
| Ten repeat thumbnails (p50 / p95 per request) | 4.50 / 4.91 | 0.69 / 0.98 | 10 → 10 | 10 → 10 | 10 → 0 |

Aggregate SQL time for the ten thumbnail requests went from 26.29 to 7.61 ms cold
and from 21.96 to 4.37 ms warm. The separate cold authorization and payload statements
cost one extra round trip. Timing across runs is sensitive to warmup and host load.
A warm hit avoids reading and decoding the original bytes.
Concurrent cold requests share one original read per key and replica. Authorization
still covers every request, including old URLs after withdrawal or photo replacement.
A replica restart or eviction causes a cold read.

## Backfill and Outbox command counts

One observation per case with batch size three. Times are DB time / elapsed time in
milliseconds and include startup effects for the first execution in each test process.
R/W/S means EF reader / nonquery / scalar. PostgreSQL `UPDATE … RETURNING` is a
reader command. These measurements use a recording publisher to isolate database calls.
Separate RabbitMQ tests exercise real publish acknowledgement, failure and recovery.

| Operation | Rows | Before R/W/S | After R/W/S | Before DB / elapsed ms | After DB / elapsed ms |
|---|---:|---:|---:|---:|---:|
| Backfill | 1 | 2/1/0 | 1/1/0 | 1.09 / 1.61 | 0.65 / 0.86 |
| Backfill | 3 | 2/3/0 | 2/1/0 | 3.98 / 32.93 | 2.01 / 21.31 |
| Backfill | 7 | 4/7/0 | 3/3/0 | 3.49 / 5.04 | 2.31 / 3.86 |
| Backfill rerun | 1 | 2/1/0 | 1/1/0 | 0.84 / 1.08 | 0.54 / 0.64 |
| Backfill rerun | 3 | 2/3/0 | 2/1/0 | 3.33 / 5.02 | 1.10 / 1.42 |
| Backfill rerun | 7 | 4/7/0 | 3/3/0 | 3.26 / 4.49 | 1.43 / 1.69 |
| Outbox delivery | 1 | 2/3/0 | 2/2/0 | 1.23 / 1.80 | 0.89 / 1.18 |
| Outbox delivery | 3 | 4/7/0 | 4/4/0 | 8.13 / 26.38 | 1.96 / 2.59 |
| Outbox delivery | 7 | 10/17/0 | 10/10/0 | 7.28 / 13.25 | 4.00 / 5.01 |
| Outbox idle pass (after 7 rows) | 0 | 1/1/0 | 1/1/0 | 0.41 / 0.65 | 0.33 / 0.44 |

Backfill uses one aggregate read and one parameterized insert per nonempty batch.
A final empty read detects the end when the final batch was full. The mapper and
deterministic message IDs are reused per listing. Every rerun staged zero new rows.
A withdrawal racing the backfill carries a newer sequence, which Matching keeps.

Outbox delivery still requires an atomic claim, a confirmed broker publish and a
lease-checked outcome per message. Only the message about to be sent is claimed.
Each pass also handles expired final attempts and reads the due IDs. The continuous
worker starts another pass immediately after a full confirmed batch. Idle and failure
paths still wait. SQLite retains the portable claim behavior.

## Local verification

Locked NuGet restore and audit, Release build with warnings as errors, and formatting
verification passed. The four unit suites passed 483 tests. The three Docker integration
suites passed 71 tests in their regular run. The one opt-in benchmark skipped in that run
and passed when invoked separately, before and after the change.

The local Coverlet line union was 92.83% overall. Changed-line coverage was 91.18%
against the starting checkout and 86.57% against the branch merge base with `origin/main`.
GitHub-hosted workflow execution and real-model inference performance were outside these
measurements. For authenticated manual smoke tests, use the
[existing Swagger and HTTP walkthrough](MATCHING_VALIDATION.md).
