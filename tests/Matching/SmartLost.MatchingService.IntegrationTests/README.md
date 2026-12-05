# Matching PostgreSQL integration tests

This suite requires Docker. Testcontainers starts disposable PostgreSQL 16 databases
with random loopback ports and test-only credentials, applies the checked-in Matching
migrations and removes the databases afterward. No application database/settings are used.
Database fixtures use [`MatchingPostgreSqlImages.Current`](MatchingPostgreSqlImages.cs),
the same digest-pinned `pgvector/pgvector:0.8.7-pg16-trixie` image as Compose and Kubernetes.

The API runs in Development because its current endpoints are development-only. Tests
replace the photo reader with static mock bytes and use the existing mock AI adapter.
Photo HTTP and AI calls use test doubles. The publication cases use the real Listings
domain and Outbox with a separate database.

- Two HTTP requests are synchronized after reading the same Pending task. PostgreSQL
  xmin permits one claim; the loser receives HTTP 409 `matching.concurrent_update`.
  Exactly one embedding is committed and the task is Ready after one attempt.
- An active final lease returns 409. Once its clock advances past expiry, the task becomes
  Failed with `matching.attempts_exhausted`, retains its attempt count and stores no vector.
  Repeating the request preserves the terminal state.
- `MatchingReadinessTests` uses a separate empty database. The readiness check reports the number of
  pending migrations and leaves the `public` schema empty; after `MigrateAsync` it is Healthy.
- `PgvectorMigrationTests` covers the pgvector database:
  - **Fresh database.** All migrations apply, the `vector` extension is 0.8.7 and
    `ImageEmbeddings.Vector` is still `real[]`. Four 1024-dimension DINOv3 unit vectors
    are ranked against `[1, 0, …]` with `"Vector"::vector <=> @query::real[]::vector`.
    The order and the cosine distances 0.2, 0.4, 1.0 and 1.6 (±1e-6) are asserted.
    Rolling back to `AddDraftPhotoAnalyses` removes only the extension and keeps the rows;
    reapplying restores the same ranking.
  - **Upgrade of a reused volume.** `postgres:16-alpine` migrates a Docker volume to
    `AddDraftPhotoAnalyses` and stores a DINOv3 embedding plus a second model version with
    case-differing text. After a clean stop, the pinned pgvector image opens the same volume.
    Before the upgrade, amcheck reports `XX002` index corruption on
    `IX_ImageEmbeddings_PhotoId_ModelVersion_PreprocessingVersion`. The test checks
    that `EnablePgvector` is pending before the upgrade and that the applied history
    matches all migrations registered by EF after `MigrateAsync`. Every B-tree index
    passes `bt_index_check`, and `ImageEmbeddingRepository` returns the original
    vector. Its cosine distance to `[0.8, 0.6, …]` is 0.04 and the other model version
    is excluded. The volume is deleted afterward.
  - **Pinned images.** `docker-compose.yml` and the Matching Kubernetes StatefulSet use the
    tested image reference.
- `ListingSnapshotConsumerTests` share one pgvector database and one `rabbitmq:4.4.0-management`
  broker. They run the Development API host with the snapshot consumer and publication worker enabled, publish
  with the Listings Outbox publisher and read outcomes from consumer log events:
  - A published snapshot is projected with normalized values. Its duplicate is Stale and
    leaves the row's `xmin` unchanged.
  - A withdrawal (2) delivered before its racing backfill snapshot (1) stays ineligible; the
    reverse order ends the same. Two API hosts then consume 40 shuffled sequences for one
    listing and the projection ends at sequence 40, ineligible.
  - A simulated database failure on the first write leaves the message unacknowledged; the
    consumer reconnects and the redelivery applies it once.
  - Malformed and sequence-0 messages are rejected. A colour above 50 characters at sequence 2
    is Suppressed (ineligible), and the older eligible snapshot is then Stale.
  - Publishing with or without a draft vector completes independently of inference. A title edit
    reuses the vector. Draft and published work share one DINOv3 call when they overlap, and a late
    worker cannot store the replaced photo's vector. The Qwen test double throws if called.
- `ListingsSuggestionFeedTests` calls both APIs with separate PostgreSQL databases and real
  pgvector. It covers 20 dismissals across two pages, a lower ranked newcomer in the Lost feed,
  concurrent dismissal retries, authoritative filtering and refill, and stale thumbnails.
  Automatic discovery covers both arrival orders, the inclusive 30-day boundary for Found dates,
  versions for Lost reports and the rejection of Found feed and update requests.
  Its focus tests use model test doubles and exercise draft proposals, manual fallback,
  recovery from failed inference, competing crop selections and cursor invalidation.
  They verify crop-to-full and crop-to-crop ranking and count model calls during paging.
  The `BrokerJourney` cases use authenticated JPEG upload, the real Listings Outbox
  processor and RabbitMQ, hosted publication and focus workers, and controlled
  adapters. `BenchmarkExactSearch` is opt-in. See the
  [verification report](../../../docs/MATCHING_VALIDATION.md) for commands and results.
- `VisualSuggestionTests` uses real pgvector and the Production API host to verify service-key
  authentication, both Lost/Found date directions, compatible current photo vectors, cross-category
  ranking, negative scores, full-precision pagination across ties, and distinct empty statuses.
- `PhotoAnalysisRedisCacheTests` starts a disposable `redis:8.8.4-alpine` container and two
  API instances with shared fake photo reader/analyzer. No database is needed. The second
  instance returns the first instance's nested labels from Redis without calling the
  analyzer, but it still reads the photo. After access is revoked, it returns 404 although
  the entry remains. The key `smartlost:matching:development:matching:photo-analysis:v1:...`
  has a 290–300 second TTL.

From the repository root:

```sh
dotnet restore src/Services/Matching/Matching.slnx --locked-mode
dotnet build src/Services/Matching/Matching.slnx --no-restore --configuration Release --warnaserror
dotnet test tests/Matching/SmartLost.MatchingService.IntegrationTests/SmartLost.MatchingService.IntegrationTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/integration/SmartLost.MatchingService.IntegrationTests --filter 'FullyQualifiedName!=SmartLost.MatchingService.IntegrationTests.ListingsSuggestionFeedTests.BenchmarkExactSearch'
```

GitHub Actions runs this suite on Linux with the same filter. Run `BenchmarkExactSearch`
separately using the [verification report](../../../docs/MATCHING_VALIDATION.md#exact-search-latency).
See [service communication](../../../src/Services/Matching/COMMUNICATION.md) and
[unit regressions](../SmartLost.MatchingService.UnitTests/README.md).

The published-suggestions performance fixture counts reader, nonquery and scalar EF
commands. See the [performance report](../../../docs/MATCHING_PERFORMANCE.md) for run
commands, returned IDs and before/after measurements.

The optional label ranker is covered in `ListingsSuggestionFeedTests.Labels.cs` for both
owner directions and across a dismissed-page boundary. Run `BenchmarkExactSearch` with
`SMARTLOST_SEARCH_LABEL_BENCHMARK=1` in addition to the usual opt-in flag to compare both
ranking modes on the same 10,000-vector fixture with saved labels.

Category coverage uses real pgvector and exercises the category migration,
exact-photo traits, Qwen outage fallback and exhaustive hybrid equivalence. Owner
walks cover miscategorized top matches, three-result pages, dismissals and stale
category/crop cursors. The opt-in benchmark compares bounded and exhaustive scoring
with different numbers of shared-category candidates.


Text-first owner tests use the real Listings Outbox, RabbitMQ and pgvector with controlled
DINO vectors and local TF-IDF. Coverage includes bilingual token normalization, full sparse
cosine norms, zero overlap, corpus backfill, Lost owner paging, cross-batch dismissals,
a later publication, catalog rename by stable ID and edits that reuse the image vector.
See the [verification report](../../../docs/MATCHING_TEXT_FIRST.md) for the historical
BGE-M3 comparison and opt-in query-plan benchmark.

`BudgetCountsRealMatchingWindowsAndContinuesEvenFromAnEmptyOrPartialPage` records the actual
SQL window sizes. It verifies the 30-candidate allowance, empty and partial continuation,
and traversal order across real TF-IDF batches with zero inference calls.
