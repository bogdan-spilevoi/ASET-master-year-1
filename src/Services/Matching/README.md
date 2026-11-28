# Matching service

The Matching service owns the derived search projection, cached image embeddings,
model versions and suggestion ranking. It can send photo bytes to the [laptop inference API](../../../AIModels/SmartLost.Ai.Api/README.md) over an authenticated HTTPS tunnel.

Shared profiling, authorization and caching behaviors are registered for MediatR. Current
demo requests have no authorization attributes: their routes remain Development-only
and suggestion eligibility is reevaluated on every request. Only the input-only
AnalyzePhotoContentQuery is cacheable; the outer AnalyzeListingPhotoQuery reads the
permitted photo on every request before dispatching it. Profiling remains active.
Matching Domain uses `ListingType` from the shared [Listings contract](../../Contracts/SmartLost.Contracts.Listings/README.md).
Matching consumes published listing snapshots through RabbitMQ when the consumer is enabled.
[Journey tests](../../../docs/MATCHING_VALIDATION.md) ·
[Published suggestions performance](../../../docs/MATCHING_PERFORMANCE.md)

## Current state

The [communication diagrams](COMMUNICATION.md) show the implemented flow and identify the optional inference client and the planned Listings integration. Update that document with service code,
configuration or test changes. If communication is unchanged, record a specific explanation
in its review notes. CI checks document changes; reviewers check diagram accuracy.

| Layer | Implemented |
| --- | --- |
| Domain | `Entities/`: `SearchListing`, `ImageEmbedding` (finite L2-normalized vectors, cosine similarity only for compatible versions), `EmbeddingPreparationTask` (lease, retry, Failed/Obsolete transitions). `ValueObjects/`: `PhotoReference`, `EmbeddingVersion`. `Enums/`: `EmbeddingPreparationState`; shared `ListingType` comes from Contracts.Listings. `Suggestions/`: `CandidatePolicy`, `RelevanceScorer`, `RankingPolicy`, `MatchSuggestion`. `Errors/`: `MatchingErrors` |
| Application | Same layout as Auth. `Commands/PrepareImageEmbedding/`, `Commands/ApplyListingSnapshot/` and `Queries/GetMatchSuggestions/`, `Queries/AnalyzeListingPhoto/` each hold their request, handler and validator. `Contracts/` holds responses and AI data; `Interfaces/` holds repository, photo, AI, selector and ranker ports; `Services/` holds `CandidateSelector`, `RelevanceRanker` and `MatchingOptions`; `Exceptions/` holds `AiInferenceException`; `Profiling/` holds `MatchingProfiler`, AI options, stage names and the decorators; the common behavior lives in BuildingBlocks |
| Infrastructure | `MatchingDbContext` (EF Core/Npgsql) with the `InitialCreate`, `AddDraftPhotoAnalyses` and `EnablePgvector` migrations, three repositories (`SearchListingRepository` includes the atomic newer-sequence upsert), `MatchingUnitOfWork` and the read-only `MatchingDatabaseHealthCheck`. `Projection/ListingSnapshotInbox` handles snapshot deliveries for the shared RabbitMQ queue consumer. HTTP inference and read-only test image directory, or demo adapters (`Mock/`), plus the development `MatchingDemoSeeder` (`Demo/`) |
| Api | ASP.NET Core entry point, development-only test endpoints, `/health/live` and `/health/ready`, OpenAPI/Swagger in Development, Dockerfile with a default `runtime` and an opt-in `migrations` target |

Set `AiRuntime:BaseUrl` and supply `AiRuntime__ApiKey` for HTTP inference. Follow the [macOS and Windows shared key setup](../../../AIModels/SmartLost.Ai.Api/README.md#shared-api-key-setup-on-macos-and-windows) when connecting a new device. With an empty URL, enable `MockAdapters:Enabled` explicitly to use the simulated adapters. The inbound demo endpoints remain Development-only. Trusted workflows can resolve ListingsPhotoClient to read private uploaded revisions using ListingsPhotos:BaseUrl and ListingsPhotos:ApiKey. Anonymous demo endpoints continue to use test photos. After upload, separate authenticated Listings POSTs enqueue draft photo work. In Kind, Matching consumes the dedicated RabbitMQ queue, stores work and Qwen suggestions in PhotoAnalyses, and commits DINO vectors to ImageEmbeddings. Drafts remain outside the candidate pool.

The Domain entities reproduce the structure of the [NMF model](SmartLost.MatchingService.Modeling/README.md)
as DDD aggregates with runtime guards. Like the ecore model, entities store the photo and
version fields as scalars, and `Photo`, `Version` and `CurrentPhoto` are computed value
objects. Runtime layers do not reference Modeling.

Rules that are not yet implemented:

- category synonym normalization (D01)

The ranking weights and threshold in `RankingPolicy.Baseline` are an uncalibrated
baseline, not validated values.

## Profiling and debugging

`AddApplication()` opts into the reusable BuildingBlocks `ProfilingBehavior<,>`.
This makes it the outermost pipeline decorator, so it also covers validation failures and
mapped domain errors. For each request it logs the following. No handler contains
measurement code.

| Recorded item | Source |
| --- | --- |
| Correlation ID | `X-Correlation-ID` header / `ICorrelatedRequest.CorrelationId` when log-safe (≤64 chars, `[A-Za-z0-9._:-]`). Otherwise the W3C trace ID or a new ID |
| Total duration, outcome, error codes | `ProfilingBehavior`, event 1301 (Information) |
| Slow operation warning | event 1302 when duration ≥ `SlowOperationThreshold` |
| Candidate selection duration and selected count | `ProfiledCandidateSelector` stage `CandidateSelection` |
| Ranking duration and processed candidate count | `ProfiledRelevanceRanker` stage `RelevanceRanking` |
| AI call duration | `ProfiledImageEmbeddingGenerator` (`Dinov3.ImageEmbedding`) and `ProfiledPhotoAnalyzer` (`Qwen3Vl.PhotoAnalysis`) |
| AI timeout, cancellation, exception type | event 1303 (Warning). The call is cancelled after `AiCallTimeout` and reported as `TimeoutException` |
| Slow AI call warning | event 1304 when duration ≥ `SlowAiCallThreshold` |

The code defaults are 2 s, 30 s and 2 min. The example settings use 2 s, 2 s and 5 s
(`Matching:Profiling`), so the demo's slow and timeout scenarios finish quickly.
The common behavior, profile/context models, correlation-ID handling and slow-operation
options live in [BuildingBlocks.Application](../../BuildingBlocks/SmartLost.BuildingBlocks.Application/README.md).
Matching retains stage names, decorators and AI-specific thresholds/timeouts. Its
MatchingProfilingOptions extends the shared ProfilingOptions. The recent-log provider
accepts both Matching categories and the shared profiling behavior category.

AI deadlines request adapter cancellation and stop awaiting an uncooperative asynchronous
adapter; late results are discarded and recorded as TimedOut. A synchronous late result
is rejected after returning. Cancellation cannot forcibly abort synchronous code or a
remote AI process; real adapters must honor the token. Non-AI stages remain awaited to
completion to preserve scoped database lifetimes.

Logs contain error codes and exception type names only. They never contain exception
messages, photo bytes or model output.

Example summary from the Compose container:

```text
Operation GetMatchSuggestionsQuery (live-ranked) finished as Succeeded in 37.3 ms. Stages: CandidateSelection=7.4ms/Succeeded/items=3; RelevanceRanking=25.5ms/Succeeded/items=3. Detail: none.
```

## Photo-analysis query cache

The existing `POST /api/matching/photo-analysis` flow checks the photo on every request,
then dispatches an input-only cacheable query. Successful labels are immutable snapshots
with a five-minute absolute TTL. The key covers photo identifiers/revision, bytes and
media type; correlation IDs do not create separate entries. Missing/no-longer-permitted
photos and inference failures are not cached. The selected adapter handles cache misses.
Compose and Kind store entries in the shared internal Redis under
`smartlost:matching:<environment>:...`, so a cached analysis survives API restarts and is
shared by replicas. Every hit is deserialized into new read-only lists, and photo access
is still checked first. Without `ConnectionStrings:Redis` (unit tests, plain `dotnet run`)
a process-local store is used. A Redis outage only means the analyzer runs again.
See [cache policy and limitations](../../../docs/QUERY_CACHING.md#matching-photo-analysis).

## Projects and dependency direction

| Project | Responsibility | Project references |
| --- | --- | --- |
| [SmartLost.MatchingService.Api](SmartLost.MatchingService.Api/SmartLost.MatchingService.Api.csproj) | Entry point, development test endpoints and composition root. | Own Application and Infrastructure; BuildingBlocks.AspNetCore. |
| [SmartLost.MatchingService.Application](SmartLost.MatchingService.Application/SmartLost.MatchingService.Application.csproj) | Matching use cases, ports, options and profiling. | Own Domain; BuildingBlocks.Application. |
| [SmartLost.MatchingService.Domain](SmartLost.MatchingService.Domain/SmartLost.MatchingService.Domain.csproj) | Search projection, embeddings, preparation tasks, eligibility and relevance rules. | BuildingBlocks.Core; Contracts.Listings. |
| [SmartLost.MatchingService.Infrastructure](SmartLost.MatchingService.Infrastructure/SmartLost.MatchingService.Infrastructure.csproj) | Matching-owned PostgreSQL persistence, file/mock photo readers, HTTP/mock inference adapters and demo seeding. | Own Application and Domain; BuildingBlocks.Infrastructure. |
| [SmartLost.MatchingService.Modeling](SmartLost.MatchingService.Modeling/README.md) | NMF structural models (design evidence). | NMF-Basics; no service runtime references. |

The focused solution also lists the four shared BuildingBlocks projects directly.
Neither this service nor BuildingBlocks references another microservice's implementation.

MatchingUnitOfWork reuses shared EfUnitOfWork<MatchingDbContext> for transaction mechanics
and keeps only its concurrency-to-domain error mapping. Explicit transaction rollback
uses the shared adapter to discard tracked changes. Inference still uses separate
claim/result saves; no transaction is held across AI calls and no Outbox is added.

## Data and integration ownership

Matching owns the `matchingservice` PostgreSQL database. Only Matching accesses it.

| Table | Contents | Key constraints |
| --- | --- | --- |
| `PhotoAnalyses` | Durable work and per-operation state for a draft photo revision, Qwen suggestions in JSONB, DINO model and dimensions | Stable ID for operation and revision, optimistic lease token and due-work index. |
| `SearchListings` | Projection of a published listing from Listings search snapshots; `Id` is the logical Listings ID | `CurrentPhotoId`/`CurrentPhotoRevision` both null or both set; `text[]` category/trait keys; `xmin` concurrency |
| `ImageEmbeddings` | Cached `real[]` vectors; pgvector reads them through the `"Vector"::vector` cast | Unique `UX_ImageEmbeddings_Target` on listing, photo, revision, model and preprocessing version |
| `EmbeddingPreparationTasks` | Durable embedding work, lease and retry state | Same unique target `UX_EmbeddingPreparationTasks_Target`; `xmin` optimistic concurrency for claims |

The database runs PostgreSQL 16.16 with pgvector 0.8.7 from the digest-pinned
`pgvector/pgvector:0.8.7-pg16-trixie` image in Compose, Kubernetes and the integration
tests. Auth and Listings keep their own `postgres:16-alpine` databases without pgvector.
The `EnablePgvector` migration creates the `vector` extension (superuser required; the local
`matchingservice` user is one) and does not change the `real[]` column, so existing DINOv3
embeddings remain usable without re-uploading photos or rerunning inference. Cosine distance
is `"Vector"::vector <=> @query::real[]::vector`. The migration also runs `REINDEX TABLE`
on the five Matching tables (including `__EFMigrationsHistory`): text indexes built by the
former Alpine (musl) image are misordered under the Debian (glibc) collation, and without the
rebuild an existing embedding is no longer found by its photo/model index. Its `Down` drops the
extension without `CASCADE` and keeps the vectors. Visual search ranks inside PostgreSQL.
The development hybrid demo reads vectors for its in-process scoring.

There are no foreign keys to Listings or Auth. Photo access goes through Listings using the
`IListingPhotoReader` port.

### Internal visual suggestions

`GET /internal/matching/listings/{listingId}/visual-suggestions?expectedSourceRevision=3&pageSize=20`
requires the `X-Listings-Photo-Key` service key configured as `ListingsPhotos:ApiKey`. It is
available outside Development and excluded from OpenAPI. The page size defaults to 20 (1–100).
Pass the returned `nextCursor` as `cursor` on subsequent requests with the same listing and
revision. A malformed cursor returns 400. A newer source revision or a stale or mismatched
source cursor returns 409.

PostgreSQL compares only current photos in the configured model and preprocessing version,
with equal dimensions. Candidates must be eligible, opposite-type and from other authors.
The actual Found date can precede the Lost date by at most one day by default. Candidates
must share a canonical category with the source. PostgreSQL can use the eligible-row GIN
index for category overlap. Colour and location contribute zero to the score. Results include listing and photo IDs and
revisions and raw cosine similarity (`1 - distance`). The cursor carries the full PostgreSQL
ordering key and listing UUID.

#### Category assignment and hybrid ranking

The Listings Outbox already supplies the normalized catalog keys. Matching preserves
specific owner-confirmed keys and normalizes known synonyms such as coffee mug and mug.
When only broad keys are present, a reliable one-object Qwen result can refine them through a
fixed vocabulary. Unknown or ambiguous results leave the confirmed keys in place. Empty
catalog keys give an empty result pool. A photo belongs to its listing's current projection.
Photo replacements and late labels are matched by the exact original photo ID and revision.
The snapshot upsert and traits completion serialize on a transaction lock keyed by listing ID
to protect the first-publication race.

`CanonicalPhotoCategories` populates existing keys in ID batches and adds the GIN and traits
target indexes. The analysis worker stages older published photos in batches of 100, using the
same deterministic request IDs as draft traits. A publication stages missing traits alongside
embedding work. Existing traits, embeddings and attempt states are reused. Inference failures
do not block publication or browsing.

`Matching:VisualLabelMaximumBonus` accepts values from 0 to 0.05 and defaults to 0.02.
Set `Matching__VisualLabelMaximumBonus=0.02` in the Matching API process environment for
a trial, or set the JSON value in Matching appsettings. For local Kind, set the value in
[the Matching ConfigMap](../../../deploy/kubernetes/base/matching/configmap.yaml) and run
`./k8s.sh deploy matching`. Set it back to 0 and restart or redeploy Matching for visual-only
ranking. Use the same value on every Matching replica.

Matching reads saved, successful Qwen traits for each exact current original photo revision.
Only a single object with an empty uncertainty list is eligible. A current active crop has no
attributed traits in this pipeline and contributes no label evidence. Shared specific legible
text earns the full bonus. Shared distinctive marking phrases earn half. The rule normalizes
case and whitespace, deduplicates observations and takes only the strongest evidence. Broad
category, type and colour alone contribute zero. Missing evidence contributes zero.

PostgreSQL filters by category before evaluating distance, then reads traits only
for the source and candidates inside the maximum possible bonus margin. It orders by
distance minus the bonus and then the listing UUID. Displayed similarity stays raw.
Category-aware cursors bind the source category keys, source representation and cap.
Older cursors and mismatches return 409. Start a fresh read without a cursor.
Browsing makes zero inference calls. [Category and ranking evaluation](../../../docs/MATCHING_CATEGORY_EVALUATION.md)

| Status | Meaning |
| --- | --- |
| Pending | The requested projection is missing or behind, or the eligible current photo lacks its embedding |
| Failed | The current photo's whole-photo preparation exhausted attempts and no compatible representation is ready |
| Unavailable | The current listing is ineligible or has no photo |
| Ready | The source embedding is available. The result page may be empty |

Candidates with pending embeddings are skipped and can appear on a fresh search once
embedded. The Listings owner feed applies authoritative visibility, pair decisions and personal dismissals. Each page reads the current projection and embeddings. The development
`POST /api/matching/suggestions` route continues to use hybrid ranking.

### Listing snapshot projection

Listings publishes a version-1 [`ListingSearchSnapshot`](../../Contracts/SmartLost.Contracts.Listings/ListingSearchSnapshot.cs)
(`listings.listing.search-snapshot`) for every change sequence of a published listing. With
`ListingSnapshots:ConsumerEnabled=true`, each API replica polls `smartlost.matching.listing-snapshots`
through the shared `RabbitMqQueueConsumer` (`IdleDelay` default 2 s, `RetryDelay` 5 s under the same
section). `ListingSnapshotInbox` checks the envelope type and version and sends
`ApplyListingSnapshotCommand`. The handler builds `SearchListing` and calls
`ISearchListingRepository.UpsertIfNewerAsync`, a single `INSERT ... ON CONFLICT DO UPDATE ... WHERE`
statement that replaces the row only when the stored `ChangeSequence` is older. The delivery is
acknowledged after the projection and any required preparation task commit together.

| Outcome | Meaning |
| --- | --- |
| Applied | Newer sequence; the projection was created or replaced |
| Stale | Equal or older sequence; retain the stored projection and check it for missing embedding work |
| Suppressed | Newer sequence with values the projection rejects, such as a colour above 50 characters; stored as ineligible at that sequence so older snapshots stay blocked |

Messages with another type or version, malformed JSON, empty listing/owner IDs, an undefined
type, or revision/sequence below 1 are rejected without requeue. A database or broker error
leaves the delivery unacknowledged for redelivery. Kubernetes enables the consumer and its
binding; Compose has no broker, so it is off there.

### Automatic published-photo embeddings

When `ListingSnapshots:ConsumerEnabled=true`, Matching also runs the publication embedding
worker. An eligible snapshot with a current photo schedules one durable task when its exact
listing, photo revision, model and preprocessing target lacks a vector. Publication completes
before inference. Title edits and duplicate snapshots reuse compatible vectors or pending work.

The worker reads the exact revision through the authenticated Listings photo client
(`ListingsPhotos:BaseUrl` / `ListingsPhotos:ApiKey`) and calls the embedding generator, without
running photo labeling. A PostgreSQL advisory lock coordinates the draft and publication
workers for that target. Busy inference and competing work defer without spending a retry.
Other failures follow the bounded preparation-task retry policy. At completion, the worker
locks and rechecks the projection before storing a vector. Ineligible or replaced targets
become obsolete. Real HTTP inference uses the `onnx:` model namespace, separate from
synthetic embeddings. Apply the `AddPublicationEmbeddingWork` migration before rollout.
Resend existing listings with the Listings snapshot backfill to enqueue older eligible photos.

The standalone [AI experiments](../../../AIModels/README.md) remain a separate solution, and there are
no project references to them.

## Local development

Create the ignored settings files from the examples (repository root):

```sh
cp src/Services/Matching/SmartLost.MatchingService.Api/appsettings.example.json src/Services/Matching/SmartLost.MatchingService.Api/appsettings.json
cp src/Services/Matching/SmartLost.MatchingService.Api/appsettings.Docker.example.json src/Services/Matching/SmartLost.MatchingService.Api/appsettings.Docker.json
```

The first file is for local `dotnet run`/EF commands (`Host=localhost;Port=5434`); the second
is mounted into the Compose container (`Host=matching-db`). The database password is the
documented development-only placeholder that also appears in `docker-compose.yml`.

Start the database, apply the migrations, then start the API. An existing
`matching-db-data` volume created by the former `postgres:16-alpine` image is reused as is;
apply the migrations before starting the API so `EnablePgvector` rebuilds its indexes:

```sh
docker compose up -d --wait matching-db
dotnet tool restore
dotnet ef database update --project src/Services/Matching/SmartLost.MatchingService.Infrastructure --startup-project src/Services/Matching/SmartLost.MatchingService.Infrastructure --context MatchingDbContext
docker compose up -d --build matching-service
```

The API is at `http://localhost:8081` (Swagger: `http://localhost:8081/swagger`). PostgreSQL is
exposed on `localhost:5434`. With `dotnet run --project src/Services/Matching/SmartLost.MatchingService.Api`
the API uses `http://localhost:5049`. API startup never creates or migrates the schema.

Inspect migrations without a database:

```sh
dotnet ef migrations list --no-connect --project src/Services/Matching/SmartLost.MatchingService.Infrastructure --startup-project src/Services/Matching/SmartLost.MatchingService.Infrastructure --context MatchingDbContext
dotnet ef migrations has-pending-model-changes --project src/Services/Matching/SmartLost.MatchingService.Infrastructure --startup-project src/Services/Matching/SmartLost.MatchingService.Infrastructure --context MatchingDbContext
```

## Local Kubernetes

Compose remains available. Kubernetes is an alternative for the same local workflow: two
API pods and a Matching-only PostgreSQL StatefulSet in the shared `smartlost-local` Kind
cluster and `smartlost` namespace. The full procedure, manifests and verification record
are in the [Kubernetes runbook](../../../deploy/kubernetes/README.md#matching-api-and-postgresql).
From the repository root:

```sh
./k8s.sh config            # once: creates the ignored deploy/kubernetes/local/matching/.env
./k8s.sh deploy matching   # build/load images, wait for matching-db, run matching-migrate, roll out
./k8s.sh ui matching       # port-forward; Swagger at http://localhost:5083/swagger
./k8s.sh migrate matching  # rerun only the migration Job
./k8s.sh logs matching-api --follow
```

Replace both password placeholders in `deploy/kubernetes/local/matching/.env` before the
first deploy. The helper creates Secret `matching-credentials` from it. The image comes
from this service's Dockerfile, and `--target migrations` builds an EF bundle for
`MatchingDbContext`. The API rolls out only after the migration Job succeeds. The local
overlay sets `Development` and `MockAdapters__Enabled=true`. PostgreSQL stays internal at
`matching-db:5432`. `deploy matching` starts the shared Redis cache and continues with a warning if readiness times out.
`POST /api/matching/demo/seed` deletes every Matching row. Run it only against a
disposable Kubernetes database.

## Health endpoints (all environments)

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `/health/live` | Runs no checks; 200 `Healthy` while the process serves HTTP. Kubernetes startup/liveness probe |
| `GET` | `/health/ready` | Connects to `matchingservice` and compares EF migration history with the checked-in migrations; 200 `Healthy` or 503 `Unhealthy`. Kubernetes readiness probe |

Readiness only reads. It never creates the schema, applies migrations or seeds data, and a
database outage does not fail liveness. Responses contain only the status text.

## Test endpoints (Development only)

All routes return 404 outside Development. They are test endpoints, not the final internal
Listings-to-Matching contract. Send `X-Correlation-ID` to see your ID in the profiling logs.

| Method | Route | Description |
| --- | --- | --- |
| `POST` | `/api/matching/demo/seed` | **Deletes all Matching rows** and inserts the fixed demo scenario; returns listing, photo and task IDs |
| `POST` | `/api/matching/demo/listings/{listingId}/embedding/process` | Processes the embedding task for a listing's current photo |
| `POST` | `/api/matching/embedding-tasks/{taskId}/process` | `PrepareImageEmbeddingCommand` by task ID |
| `POST` | `/api/matching/suggestions` | `GetMatchSuggestionsQuery`; body `{ "listingId", "expectedSourceRevision" }` |
| `POST` | `/api/matching/photo-analysis` | `AnalyzeListingPhotoQuery`; body `{ "listingId", "photoId", "photoRevision" }` |
| `GET` | `/api/matching/demo/logs?count=10` | Most recent Matching log entries, newest first (`count` 1–100, default 10) |

The logs endpoint reads an in-memory buffer of the last 100 entries, registered only in
Development. It keeps Information-or-higher entries from `SmartLost.MatchingService.*`
categories, such as profiling events 1301–1304; framework logs are skipped. Each entry has
a timestamp, level, category, event ID/name, message and exception type name. Exception
messages are never stored, and the buffer is cleared when the API restarts.

AI failures (timeout, unavailable runtime, version mismatch) return 503 with the Matching
error code. Validation errors return 400, missing tasks/photos 404 and lease or revision
conflicts 409.

[MatchingService.Api.http](SmartLost.MatchingService.Api/MatchingService.Api.http) contains the whole
flow. The seeded scenario has a Lost black backpack source (`10000000-…-0001`) and these Found listings:

| Listing | Purpose | Expected result |
| --- | --- | --- |
| `20000000-…-0001` | Same mock photo, place and day | Top suggestion; visual similarity 1.0 after embeddings |
| `20000000-…-0002` | Blue backpack elsewhere, two days later | Lower relevance; visual similarity ≈ 0.4 |
| `20000000-…-0003` | No photo | Metadata-only suggestion; `visualSimilarity` is null |
| `20000000-…-0004/5/6` | Other category, same author, found three days before the loss | Excluded |
| `30000000-…-0001/2/3` | Ineligible listings with `slow:`, `timeout:` and `error:` mock photos | Profiling warnings 1304, 1303 TimedOut and 1303 Failed |

Photo IDs are the listing ID with its second group set to `f0f0`. Mock embeddings are
deterministic: each word of the mock appearance maps to a fixed direction, so shared words
produce partial similarity. They do not represent real DINOv3 output.

## Tests

```sh
dotnet restore src/Services/Matching/Matching.slnx --locked-mode
dotnet build src/Services/Matching/Matching.slnx --no-restore --configuration Release --warnaserror
dotnet test tests/Matching/SmartLost.MatchingService.UnitTests/SmartLost.MatchingService.UnitTests.csproj --no-build --no-restore --configuration Release --collect:"XPlat Code Coverage" --settings coverage.runsettings
```

The [unit suite](../../../tests/Matching/SmartLost.MatchingService.UnitTests/README.md) covers the NMF
model, Domain, Application, Infrastructure (EF InMemory, migration model, readiness check) and the HTTP
endpoints through `WebApplicationFactory`. It needs no database or Docker. The
[integration suite](../../../tests/Matching/SmartLost.MatchingService.IntegrationTests/README.md)
uses disposable PostgreSQL 16 with pgvector to verify concurrent claims through HTTP, persisted
attempt-limit recovery, that readiness fails until migration without creating tables, fresh and
upgraded pgvector migrations, exact cosine distances for known vectors, and the snapshot consumer
against real RabbitMQ (duplicates, out-of-order and racing backfill deliveries, two replicas,
acknowledgement after commit, rejection and suppression). Both suites are included in Matching.slnx and the root solution.

Infrastructure translates EF concurrency failures to `matching.concurrent_update`
(HTTP 409) without adding EF dependencies to Application. Before another claim, expired
work at MaximumAttempts becomes Failed with `matching.attempts_exhausted`; active leases
remain protected. No schema migration is needed for these behavior changes.

## Local verification

On 2026-11-28, the Listings snapshot projection was checked locally (not in hosted CI): the
Matching unit suite (123 tests) and PostgreSQL/RabbitMQ integration suite (12 tests, including
four `ListingSnapshotConsumerTests`) passed, as did the Listings, Auth and BuildingBlocks suites.
Removing the newer-sequence `WHERE` clause made three consumer tests fail. No Kind cluster was
started, so the Kubernetes consumer, bindings and backfill `kubectl exec` were only rendered and
inspected.

On 2026-11-28, pgvector enablement was checked locally (not in hosted CI): the Matching unit
suite (118 tests) and PostgreSQL integration suite (8 tests, including the three
`PgvectorMigrationTests`) passed, with every executable line of the changed DbContext and
migration covered. Aset.slnx locked restore, Release build and format verification passed,
`has-pending-model-changes` reported no drift, `docker compose config`, the Kustomize render
and the CI-pinned Trivy 0.74.0 misconfiguration scan of `deploy/kubernetes` passed. A manual
Docker run with UID 70, a read-only root filesystem and `PGDATA` in a subdirectory started the
pinned image on a fresh volume and on a volume initialized by `postgres:16-alpine`. No Kind
cluster or Compose stack was started.

On 2026-11-20, the Kubernetes setup was verified on a local Kind cluster: migration Job
reruns, the active-Job guard, readiness, Swagger through the port-forward, suggestions
after seeding a disposable database, data retained across PostgreSQL pod replacement, and
unready-without-restart while the database was down. See the
[runbook record](../../../deploy/kubernetes/README.md#matching-verification-on-2026-11-20).
The same day, the Matching unit suite (100 tests) and PostgreSQL integration suite (3 tests)
passed, with 17/17 changed executable lines covered. The Aset.slnx restore, build and format
checks also passed. These are local checks, not a hosted CI run.

On 2026-11-08, locked restore with NuGet audit, Release build with warnings as errors,
info-severity format verification, 248 solution unit tests and 18 integration tests passed.
The two new Matching PostgreSQL tests verify concurrent HTTP 200/409 outcomes and durable
failure after an exhausted expired lease. Merged unit Coverlet reports measured 94.78%
overall and 100% of executable lines changed by this fix. Solution/lock inventory and
relative documentation links were checked. These are local checks, not a hosted CI run.

## Design references

- [Team 3 matching suggestions BPMN](../../../docs/bpmn/team3-matching/README.md)
- [MDD iteration report and verification evidence](../../../docs/MDD_ITERATIONS.md)
- [Repository development guide](../../../README.md)
- [BuildingBlocks](../../../docs/BUILDING_BLOCKS.md)
- [Planned application architecture](../../../docs/SMARTLOST.md)
- [Matching component diagrams](../../../docs/diagrams/member-5/README.md)
- [Azure and local AI plan](../../../docs/AZURE_STUDENT_ARCHITECTURE.md)

## Shared contract

Both Matching and Listings use `SmartLost.Contracts.Listings.ListingType` from the
[contract library](../../Contracts/SmartLost.Contracts.Listings/README.md), included in
Matching.slnx. The local runtime enum has been removed; the generated NMF enum remains
separate and its names/values are checked against the contract. Lost/Found numeric
values are unchanged, so no database migration is required.

The host database port is 5434, leaving 5433 for Listings and 5432 for Auth. Container
connections continue using `matching-db:5432`; existing local settings must use 5434.

## Owner-confirmed photo focus

Apply migrations through `CanonicalPhotoCategories` before deploying Matching.
Focus jobs defer HTTP 429 using Retry-After or bounded backoff without spending a failure attempt. The service stores
localization and crop jobs in `PhotoFocusJobs` and keeps the selected and active crop
IDs for each original revision in `PhotoFocusSelections`. The worker starts when the
Listings service key is configured. Set `PhotoFocus:WorkerEnabled=false` to stop it.
Operations use the existing authenticated Listings/Matching HTTP link.

Qwen proposals are independent of the labels operation and do not select a crop.
A confirmation uses the current selection ID to prevent lost updates, then schedules
DINOv3 on a rendered crop. The completed vector and active pointer commit together,
provided the job still owns the lease and selection. The pgvector query chooses the
active compatible representation for both sides and uses the whole-photo vector
when there is no compatible active crop. The cursor includes the source
representation ID. Visual paging only uses persisted evidence.
