# Matching unit tests

The suite covers the NMF model and the runtime Matching code. Runtime tests live in
[Runtime/](Runtime/) and use in-memory fakes for the repository, photo and AI ports:

- [AiRuntimeTests](Runtime/AiRuntimeTests.cs) exercises the HTTP adapters through the existing endpoints, image selection by revision, authentication headers, version mapping, upstream failures and configuration errors.
- `MatchingDomainTests`: SearchListing normalization and guards, photo/version value
  objects, embedding normalization and compatibility, and preparation-task transitions.
- `MatchingRankingTests`: the eligibility rules (including the 30-day Found-before-Lost
  tolerance), weighted relevance with missing evidence, thresholds and cached-vector ranking.
- `MatchingHandlerTests`: suggestion statuses, embedding preparation success, obsolete
  and retry paths, and photo-analysis error mapping.
- `VisualSuggestionQueryTests` and `VisualSuggestionSearchTests`: service authentication,
  status and cursor handling, and the PostgreSQL parameter and result shape. The repository
  test supplies a scalar-only result reader without opening a connection.
- `PhotoAnalysisCachingTests`: real MediatR cache hits, photo-access rechecks, validation
  before reads, photo/version/content/media-type isolation, absolute expiration,
  correlation-ID reuse, retry after inference failures and immutable nested snapshots.
  They run through the serialized process-local store, so hits are compared by content;
  real Redis is covered by the integration suite.
- `MatchingProfilingTests`: stage and AI decorators, timeouts, cancellations, failures,
  slow-call warnings, correlation-ID sanitization and the MediatR pipeline order.
- `MatchingInfrastructureTests`: the `InitialCreate` migration and the `EnablePgvector`
  migration (extension annotation, five `REINDEX TABLE` statements, no column change,
  `DROP EXTENSION IF EXISTS vector` on rollback). The SQL test uses `MapCoordinates` as
  the boundary for upgrade and rollback and generates scripts without a database connection.
  Infrastructure tests also cover EF repositories and unit of work on the EF InMemory provider, the demo
  seeder, the mock photo/DINOv3/Qwen adapters and the read-only database readiness check
  (refused loopback connection and pending-migration result mapping).
- `ListingSnapshotProjectionTests`: Applied/Stale ordering and normalization in the
  `ApplyListingSnapshotCommand` handler, suppression of unacceptable values that blocks older
  snapshots, validator codes, the inbox's type/version/JSON checks and failure rejection, and
  consumer registration only when `ListingSnapshots:ConsumerEnabled` is true.
- `MatchingApiTests`: the HTTP test endpoints through `WebApplicationFactory` with EF InMemory. Only the hanging-inference scenario uses a 200 ms deadline so a busy test runner can still complete the successful slow scenario.
  This covers the seeded flow, the recent-logs endpoint and buffer, 400/404/409/503 mapping, the Development-only restriction,
  the startup checks for the mock opt-in and connection string, and `/health/live` (200
  without database checks) versus `/health/ready` (503 without relational migration history).

No real database, AI runtime or Docker is used. The readiness test only attempts a refused
connection to `127.0.0.1:1`. Key sets are stored as PostgreSQL
`text[]` in production and as a delimited string on the InMemory provider.

MatchingRegressionTests covers ignored AI cancellation/late results, deadline classification,
caller cancellation, exhausted expired leases, domain attempt guards and the Infrastructure
concurrency-to-domain mapping. Shared profiling registration and concurrent/nested context
isolation are tested in BuildingBlocks. The
[PostgreSQL integration suite](../SmartLost.MatchingService.IntegrationTests/README.md)
additionally checks actual xmin claim races through HTTP and durable terminal states.

## NMF model tests

The metamodel test compares its generated `ListingType` names and numeric values with
the shared `SmartLost.Contracts.Listings` enum. This guards structural-model drift;
the integrated runtime model uses the shared contract independently of NMF.

The SearchListing model includes nullable CurrentPhotoId/CurrentPhotoRevision. Tests
check optional metadata/defaults, scalar notifications, reflective clearing, and XMI
round trips after photo removal, replacement or revision. Historical embeddings remain
independent roots; their stored photo pair can differ from the current projection.
No runtime cache selector, pair validator or ranking algorithm is implied by these tests.

Tests reference the separate [NMF Modeling library](../../../src/Services/Matching/SmartLost.MatchingService.Modeling/README.md).
They verify the structural SearchListing/ImageEmbedding/EmbeddingPreparationTask model, metadata, non-containment
projection references, identity resolution, observable attributes and
XMI round trips preserving vector order, duplicate components and model versions.
They do not implement matching/ranking or validate inference quality. No database,
external AI runtime or Docker is used. The project is included in Matching.slnx and Aset.slnx.

Preparation-task tests cover Pending, Processing, Ready, Failed and Obsolete XMI data,
captured photo/model targets, optional retry/lease/error fields, reference collection
adapters and reflective notifications. They exercise model data, not execution of a
worker, database claim, retry policy or atomic checkpoint/embedding transaction.

From the repository root after restore/build:

```sh
dotnet test tests/Matching/SmartLost.MatchingService.UnitTests/SmartLost.MatchingService.UnitTests.csproj --no-build --no-restore --configuration Release --collect:"XPlat Code Coverage" --settings coverage.runsettings
```

Coverlet includes generated NMF implementation; the existing strictly-above-80% gates
remain unchanged. Temporary XMI files are deleted by the tests.

Both NMF enum values and runtime SearchListing.Type are checked against the shared
Contracts.Listings ListingType; the old runtime Domain enum is absent after integration.
