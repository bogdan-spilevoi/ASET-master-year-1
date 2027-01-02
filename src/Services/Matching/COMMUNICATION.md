# Matching communication diagram

Matching runs as an ASP.NET Core API with its own PostgreSQL database. The Application layer
implements suggestion ranking, embedding preparation, photo analysis and suggestion update
reads through MediatR. Every request passes through the profiling pipeline behavior and profiling
decorators. The HTTP adapter calls the configured laptop runtime. Development demo routes
use mounted test images. The separate `ListingsPhotoClient` reads uploaded photos on the
private service listener. The internal analysis status route requires the shared service key.
Automated tests compose simulated photo and inference adapters.

Browser cookie transport review for the shared ASP.NET Core library. Auth and Listings
opt into the cookie adapter. Matching's private HTTP routes use the service key, and its
event consumers use RabbitMQ credentials.

## Azure staging scale-to-zero

These paths apply when the workload's Matching scaling rules are enabled.

```mermaid
sequenceDiagram
    participant L as Listings
    participant O as Listings Outbox publisher
    participant R as RabbitMQ
    participant A as Azure Container Apps scaler
    participant M as Matching API and hosted workers
    participant DB as Matching PostgreSQL
    O->>R: 1. Declare the durable queues and publish draft requests or listing snapshots
    A->>R: 2. Check both queue depths over private AMQP
    A->>DB: 3. Check due work and outstanding claims using the read-only scaler role
    alt Either queue has work or PostgreSQL work is due
        A->>M: 4. Start the Matching replica
        M->>R: 5. Consume and acknowledge broker work after the database commit
        M->>DB: 6. Process new work or resume a durable retry
    else An internal HTTP request arrives
        L->>A: 7. Call the Matching API through internal ingress
        A->>M: 8. Start the replica and route the request
    end
```

The PostgreSQL rule covers photo analysis, photo focus, published embeddings,
automatic suggestions and lexical backfill. Future retries can become due
after scale-in. Their schedule is kept in PostgreSQL.

## Local performance metrics

```mermaid
sequenceDiagram
    participant B as RabbitMQ
    participant M as Matching API and hosted workers
    participant DB as Matching PostgreSQL
    participant AI as Remote Qwen and DINO API
    participant P as Local Prometheus
    B->>M: 1. Deliver the initial live publication snapshot
    M->>DB: 2. Commit projection and check for the current compatible vector
    alt Compatible vector is already cached
        M->>M: 3. Record time to searchable photo after projection commit
    else Original vector is pending
        M->>DB: 3. Retain the publication timestamp on the preparation task
        M->>AI: 4. Request the DINO vector
        AI-->>M: 5. Return vector or failure, including 429
        M->>M: 6. Measure inference round-trip and outcome
        M->>DB: 7. Commit the vector or save the task for retry
        M->>M: 8. Record time to searchable photo after a successful vector commit
    end
    M->>P: 9. Periodically export HTTP, database, AI and publication timing metrics when enabled
```

## Published lexical preparation

```mermaid
sequenceDiagram
    participant L as Listings Outbox
    participant B as RabbitMQ
    participant M as Matching snapshot consumer
    participant DB as Matching PostgreSQL
    participant W as Lexical backfill worker
    L->>B: 1. Publish committed search snapshot with confirmed metadata
    B->>M: 2. Deliver snapshot
    M->>DB: 3. Apply newer sequence and update sparse postings and DF in the same transaction
    M-->>B: 4. Acknowledge after commit
    W->>DB: 5. Backfill a bounded batch and commit the indexed markers
    alt Storage failure
        W->>W: 6. Wait before retrying the uncommitted rows
    end
```

## On-demand analysis of private drafts

```mermaid
sequenceDiagram
    actor Owner
    participant L as Listings
    participant O as Listings Outbox
    participant R as RabbitMQ
    participant M as Matching
    participant DB as Matching PostgreSQL
    participant AI as Laptop AI
    Owner->>L: 1. Angular requests traits and embedding after draft creation via Listings
    L->>O: 2. Enqueue once for owned draft and current photo revision
    L-->>Owner: 3. 202 with analysis URL
    O->>R: 4. Publish versioned request with broker confirmation
    R->>M: 5. Deliver request
    M->>DB: 6. Insert pending work idempotently before acknowledgement
    M->>L: 7. Claim work and fetch exact private photo using service key
    M->>AI: 8. Run requested model
    M->>DB: 9. Save suggestions or embedding and completion state
    Owner->>L: 10. GET analysis with JWT
    L->>M: 11. Retrieve current results via authenticated internal call
    L-->>Owner: 12. Return independent states and advisory suggestions
```

Pending includes the interval before broker delivery. Matching retries transient failures and recovers expired claims. A busy laptop defers work without spending an attempt. A missing photo revision or exhausted attempts produces Failed. Outbox delivery failure is visible even if Matching never received the request. Repeated POSTs for the same operation and photo revision return the original request.

## Authenticated draft upload and private photo read

```mermaid
sequenceDiagram
    actor User
    participant Listings
    participant DB as Listings PostgreSQL
    participant Matching
    User->>Listings: 1. POST JWT, Lost/Found and image (multipart)
    Listings->>DB: 2. Commit draft, photo metadata and bytes together
    Listings-->>User: 3. Return 201 and listing/photo revisions
    Matching->>Listings: 4. GET exact revision on private port with service key
    Listings->>DB: 5. Read payload by listing, photo and revision
    Listings-->>Matching: 6. Return original JPEG/PNG bytes or 404
```

Arrow 4 is a separate trusted client operation. Upload does not dispatch it automatically. Invalid JWTs and invalid images fail before persistence. A missing or invalid service key returns 401 on the internal listener. Public reads exclude drafts.

## Current implemented interactions

Solid arrows describe the implemented runtime paths for Development requests.

```mermaid
flowchart LR
    Client["Developer / .http file"]
    Api["MatchingController / MatchingDemoController (Development only)"]
    Seeder["MatchingDemoSeeder"]
    Mediator["MediatR ISender"]
    Profiling["BuildingBlocks ProfilingBehavior (outermost)"]
    Pipeline["ExceptionToResult + Authorization + Validation + Caching behaviors"]
    Handler["Use-case handler"]
    Selector["ProfiledCandidateSelector -> CandidateSelector"]
    Ranker["ProfiledRelevanceRanker -> RelevanceRanker"]
    AiDecorators["ProfiledImageEmbeddingGenerator / ProfiledPhotoAnalyzer"]
    TestPhotos["Directory photo reader: mounted JPEG/PNG revision"]
    Profiler["MatchingProfiler / shared IProfilingContext"]
    Logs[("ILogger events 1301-1304 (container stdout)")]
    DB[("matchingservice PostgreSQL: SearchListings, ImageEmbeddings, EmbeddingPreparationTasks")]

    Client -->|"1. HTTP POST with optional X-Correlation-ID"| Api
    Api -->|"1.1 demo/seed: delete all rows, insert fixed scenario"| Seeder
    Seeder -->|"1.2 Write projections and Pending tasks"| DB
    Api -->|"2. Send query/command"| Mediator
    Mediator -->|"3. Start profile and resolve correlation ID"| Profiling
    Profiling -->|"4. Continue pipeline"| Pipeline
    Pipeline -->|"5. Valid request"| Handler
    Handler -->|"6. Suggestions: read source projection"| DB
    Handler -->|"6.1 Select candidates"| Selector
    Selector -->|"6.1.1 Read eligible opposite-type projections; prefer exact category, then broader class if none qualify"| DB
    Handler -->|"6.2 Rank candidates using projected pin distance when available"| Ranker
    Ranker -->|"6.2.1 Read cached vectors only"| DB
    Selector -->|"6.3 Record duration and counts"| Profiler
    Ranker -->|"6.3 Record duration and counts"| Profiler
    Handler -->|"7. Embedding: load task/projection; commit claim"| UOW["MatchingUnitOfWork"]
    UOW -->|"7.0 SaveChanges with xmin concurrency"| DB
    UOW -->|"7.0.1 Competing update: DomainException -> HTTP 409"| Pipeline
    Handler -->|"7.1 Read photo revision"| TestPhotos
    Handler -->|"7.2 Embedding call on pending task"| AiDecorators
    Handler -->|"8.1 Analysis: recheck requested photo access every time"| TestPhotos
    Handler -->|"8.2 After photo read succeeds, dispatch AnalyzePhotoContentQuery"| AnalysisCache["MediatR CachingBehavior / DistributedQueryCache"]
    AnalysisCache -->|"8.2.1 Read/write smartlost:matching:<env>:... (300-second absolute TTL)"| Redis[("Redis (Compose/Kind; process-local store without ConnectionStrings:Redis)")]
    AnalysisCache -->|"8.3 Miss, unreadable entry or Redis unavailable: analyze permitted photo bytes"| AiDecorators
    AnalysisCache -->|"8.4 Success: deserialized read-only labels, also on other replicas"| Handler
    AiDecorators -->|"7.3 POST JPEG or PNG up to 10 MiB and 16 MP with API key over HTTPS"| Runtime["AI inference API"]
    Runtime -->|"7.3.2 Run two DINO slots and a shared Qwen slot for analysis and localization; DINO queue holds up to 16"| Models["DinoVision or QwenVision"]
    Models -->|"7.3.3 Vector/version or labels; failure becomes 502"| Runtime
    Runtime -->|"7.3.4 JSON, unavailable or timeout. Full DINO queue, 30s queue wait or busy Qwen returns 429 with Retry-After"| AiDecorators
    AiDecorators -->|"7.4 Record duration, timeout, cancellation or failure"| Profiler
    Handler -->|"7.5 Commit vector + Ready, or retry/exhausted Failed with sanitized code"| DB
    Profiler -->|"9. Warn on AI problems and slow AI calls"| Logs
    Profiling -->|"10. Log outcome, total duration and stages; warn above threshold"| Logs
    Logs -->|"10.1 Copy last 100 Matching/shared profiling entries (Development)"| LogBuffer["RecentLogBuffer"]
    Client -->|"12. GET demo/logs?count=10"| Api
    Api -->|"12.1 Read newest entries"| LogBuffer
    Api -->|"11. JSON result or problem details (AI failures: 503)"| Client
```

Failure and retry paths that are implemented:

- **Suggestions.** A missing or older projection returns `Pending`. An ineligible source
  returns `Unavailable`. A newer projection returns the 409 `matching.source_revision_newer`
  conflict. An empty candidate pool returns `Ready` with no suggestions.
- **Embedding preparation.** An outdated photo/model target becomes `Obsolete` without
  inference. A task that is not due returns 409. The following failures return the task to
  `Pending` with `NextAttemptAtUtc`, or make it `Failed` at `MaximumAttempts`:
  - an unavailable photo
  - an AI timeout
  - an `AiInferenceException`
  - a version mismatch
  - an invalid vector

  If the caller cancels, the lease is left to expire. A later claim retries only while the
  attempt budget remains; an expired final lease becomes Failed without another inference.
  Competing xmin updates become the 409 matching.concurrent_update conflict. AI deadlines
  request cancellation, discard late results and report TimedOut; uncooperative asynchronous
  adapters are no longer awaited, and real adapters must stop their own work on cancellation.
  No worker re-runs due tasks automatically; they are processed through the test endpoints.
- **Photo analysis.** The uncached outer query rechecks photo access before every cache
  lookup. Missing/no-longer-permitted photos return 404; AI failures return 503 and are
  not cached. Only input-only inference is cached: photo identifiers/revision, bytes and
  media type form the key, excluding correlation ID. Hits skip inference, while misses
  retain the bounded AI call and error mapping. Successful nested label lists are frozen
  and come back from Redis as read-only lists; absolute expiry is 300 seconds. If Redis is
  unavailable or an entry is unreadable, inference runs once and the request still
    succeeds; write failures are only logged (warning 2103/2104). The HTTP adapter sends the
    test image to the configured runtime. Non-success or malformed responses follow the
    existing inference failure path.

## Listing search snapshot projection

Listings sends a version-1 `listings.listing.search-snapshot` for every change sequence of a
published listing (see the [Listings diagram](../Listings/COMMUNICATION.md#current-listing-search-snapshots)).
When `ListingSnapshots:ConsumerEnabled` is true, each Matching API replica runs the shared
`RabbitMqQueueConsumer` on `smartlost.matching.listing-snapshots`. Solid arrows are implemented.

```mermaid
sequenceDiagram
    participant R as RabbitMQ smartlost.matching.listing-snapshots
    participant C as RabbitMqQueueConsumer (each API replica)
    participant I as ListingSnapshotInbox
    participant H as ApplyListingSnapshotCommandHandler
    participant DB as Matching PostgreSQL projection and tasks
    C->>R: 1. BasicGet, manual acknowledgement
    C->>I: 2. Handle body in a fresh scope
    I->>I: 2.1 Check envelope type and version 1, parse the JSON contract
    I->>H: 3. MediatR command (profiling, validation of identity and sequence)
    H->>H: 3.1 SearchListing.Create normalizes and validates values
    H->>DB: 4. Begin transaction and apply snapshot when ChangeSequence is newer
    H->>DB: 4.1 Schedule eligible current photo when its exact version lacks an embedding
    H->>DB: 4.2 Commit projection and task together
    H-->>I: 5. Applied, Stale or Suppressed
    I-->>C: 6. true
    C->>R: 7. BasicAck after the transaction committed
```

Failure and retry paths:

- **Duplicate or older snapshot.** The conditional update affects no row (Stale), and the
  delivery is acknowledged. A withdrawn listing at sequence N cannot become searchable from a
  snapshot below N, including a backfill snapshot that raced the withdrawal.
- **Concurrent replicas.** Both consumers poll the same queue. PostgreSQL serializes the
  single statement per listing row, so the highest sequence wins regardless of order.
- **Values Matching cannot store** (for example a colour above 50 characters). Arrow 4 instead
  records the newer sequence as ineligible, keeping other columns or inserting a placeholder
  (Suppressed), so older snapshots stay blocked.
- **Unprocessable message** (wrong type/version, malformed JSON, empty IDs, sequence below 1).
  The inbox returns false and the consumer rejects it without requeue; there is no broker DLQ.
- **Database or broker failure.** The exception skips arrow 7. The consumer disposes its
  channel and reconnects after `ListingSnapshots:RetryDelay`, and RabbitMQ redelivers the
  unacknowledged message.

### Published photo preparation

```mermaid
sequenceDiagram
    participant W as Published embedding worker
    participant DB as Matching PostgreSQL
    participant L as Listings private photo endpoint
    participant AI as Embedding generator
    W->>DB: 1. Claim due task with an expiring lease
    W->>DB: 2. Try exact target lock and check for a compatible draft or published vector
    alt Compatible vector missing and lock acquired
        W->>L: 3. Read photo by listing ID, photo ID and revision using service key
        W->>AI: 4. Generate embedding for that photo
    end
    W->>DB: 5. Lock and recheck eligible current photo, then commit vector and task state
```

The draft embedding worker uses the same target lock. If work is busy, Matching
defers it. Other transient failures are retried up to the attempt limit. A replaced
or ineligible photo is marked obsolete rather than receiving a late result. Processing
uses the configured DINOv3 adapter or the distinct synthetic adapter.

### Automatic suggestion discovery

```mermaid
sequenceDiagram
    participant P as Snapshot, embedding or crop writer
    participant DB as Matching PostgreSQL
    participant W as Automatic suggestion worker
    participant L as Listings API for Lost owners
    participant A as Matching internal API
    P->>DB: 1. Commit a changed projection or current photo representation
    DB->>DB: 1.1 Queue the affected report in the same transaction
    W->>DB: 2. Rank eligible opposite reports, allowing Found up to 30 days before Lost by default
    DB->>DB: 2.1 Save canonical pairs and advance the Lost version for a new photo pair
    W->>DB: 2.2 Commit the results and remove the processed work token
    alt Storage failure
        W->>DB: 2.3 Defer the same queued work for retry
    end
    L->>A: 3. Read suggestion-updates with owner-checked revision and service key
    A->>DB: 3.1 Read the persisted version for the requested Lost projection
    A-->>L: 3.2 Return a decimal version or 409 for a newer projection
```

The worker runs alongside the snapshot consumer and uses the configured ranking score and
saved vectors. Changes to the same report merge into one queued row. A later write keeps its
own work token while the earlier evaluation completes. Scoring the same photo pair again keeps
its version. Migration `AutomaticSuggestions` installs the queue and triggers without an
automatic historical backfill. The update read returns zero for Found projections. The
Lost owner's panel uses its version to signal new suggestions while keeping the displayed
page and cursor. The owner can browse or request a fresh ranking explicitly.

## Database schema and pgvector

Compose, Kubernetes and the integration tests run Matching's database on the digest-pinned
`pgvector/pgvector:0.8.7-pg16-trixie` image. Migrations are applied explicitly: by the EF CLI
for Compose, by the `matching-migrate` bundle Job in Kubernetes and by `MigrateAsync` in the
integration tests. API startup never migrates. Solid arrows are implemented.

```mermaid
sequenceDiagram
    participant Op as EF CLI / migrate Job / integration test
    participant DB as Matching PostgreSQL + pgvector
    participant API as Matching API
    Op->>DB: 1. Read __EFMigrationsHistory and apply pending migrations in one transaction
    Op->>DB: 1.1 EnablePgvector: reuse vector or install it if absent
    Op->>DB: 1.2 REINDEX TABLE for the five Matching tables
    DB-->>Op: 2. Commit, or roll back and exit nonzero
    API->>DB: 3. /health/ready compares migration history (read-only)
    API->>DB: 4. Existing repositories read and write ImageEmbeddings.Vector as real[]
```

Arrow 1.2 rebuilds text indexes written by the former `postgres:16-alpine` (musl) image.
They are misordered under glibc collation, and an existing embedding cannot be found by its
photo/model index until they are rebuilt. Azure database bootstrap installs `vector` as
the server administrator before the scoped migrator runs arrow 1.1. If `vector` is absent
and the migrator cannot install it, the migration rolls back (arrow 2). Until it is applied,
readiness returns 503. The development hybrid ranking loads vectors into memory (arrow 6.2.1
above). Internal visual ranking uses pgvector. Auth and Listings databases are separate and
have no pgvector.

## Published photo categories

```mermaid
sequenceDiagram
    participant L as Listings Outbox
    participant M as Matching snapshot consumer
    participant D as Matching PostgreSQL
    participant W as Matching analysis worker
    participant P as Listings private photo API
    participant Q as Qwen runtime
    L->>M: 1. Deliver sequenced snapshot with normalized owner catalog keys
    M->>D: 2. Apply newer projection and stage missing traits and embedding work
    D->>D: 2.1 Populate canonical keys for the exact current photo
    W->>D: 3. Keyset-stage historical traits and lease due work
    W->>P: 4. Read an exact photo revision
    W->>Q: 5. Request traits outside the projection transaction
    W->>D: 6. Save traits or retry according to capacity and attempt state
    D->>D: 6.1 Refresh keys only if the saved traits still refer to the current photo
```

## Internal visual suggestions

```mermaid
sequenceDiagram
    participant C as Trusted service caller
    participant A as Matching internal API
    participant Q as GetVisualSuggestions query
    participant DB as Matching PostgreSQL and pgvector
    C->>A: 1. GET visual suggestions with service key, revision and optional cursor
    A->>A: 2. Verify X-Listings-Photo-Key
    A->>Q: 3. Validate page request and read source with ranked candidates
    Q->>DB: 4. Execute one search statement with the source revision and cursor
    DB->>DB: 4.1 Apply the shared default 30-day date tolerance and shortlist by TF-IDF cosine in batches of ten
    DB->>DB: 4.2 Within each batch compare DINO vectors and order by weighted text and image score then UUID
    DB-->>Q: 5. Source metadata, ranked revisions, raw distances and full-precision ordering keys
    Q-->>A: 6. Return status, similarities and per-hit continuations for ready rows
    A-->>C: 7. Return the status and page
```

A missing or incorrect key returns 401 before dispatch. Invalid input returns 400. A newer
projected revision or a cursor bound to a different source returns 409. Sources awaiting a
vector return Pending. Candidates awaiting vectors are omitted until a fresh search can
read their ready embeddings. Exhausted current-photo work reports Failed when there is no
compatible stored representation. Listings calls the route from its owner feed and rechecks each
batch against its own state. Matching reads only its own database for this query.
Each continuation binds the source text fingerprint, photo representation, weights, corpus version and
revision, plus the text batch and the consumed position within its final order.
Browsing reads only saved embeddings and makes zero inference calls.

## Local Kubernetes alternative

The [local Kubernetes runbook](../../../deploy/kubernetes/README.md#matching-api-and-postgresql)
runs two Matching API pods and a Matching-only PostgreSQL StatefulSet in the shared
`smartlost-local` Kind cluster and `smartlost` namespace. Root Compose remains available;
its `matching-db-data` volume is not adopted. Solid arrows show the configured local deployment.

```mermaid
flowchart LR
    Operator["Developer / k8s.sh in explicit kind-smartlost-local context"]
    AiConfig["Ignored local/matching-ai/.env"]
    AiSecret["Required matching-ai-runtime Secret"]
    Build["Matching Dockerfile: default runtime + opt-in migrations target"]
    Images["Kind node image store"]
    Config["ConfigMaps matching-settings + matching-environment; Secret matching-credentials"]
    Database["Headless matching-db:5432 / one PostgreSQL 16 + pgvector pod (UID 70)"]
    Storage[("PVC: database-data-matching-db-0")]
    Migration["Job matching-migrate: EF bundle"]
    Pod["Deployment matching-service: 2 API pods on :8080 (Development)"]
    Service["ClusterIP matching-service:80"]
    Forward["kubectl port-forward: localhost:5083"]
    Client["Browser / HTTP client"]
    Operator -->|"0. Validate local HTTPS origin and shared key before cluster work"| AiConfig
    Operator -->|"1. Build API and migration images"| Build
    Build -->|"2. Load both images into Kind"| Images
    AiConfig -->|"2.1 After namespace setup, apply validated AI settings"| AiSecret
    Operator -->|"3. Create database Secret, Service and StatefulSet; wait for pg_isready"| Database
    Database -->|"3.1 Initialize or reopen PostgreSQL data"| Storage
    Config -->|"3.2 PostgreSQL password"| Database
    Operator -->|"4. Recreate finished Job; refuse while one is active"| Migration
    Config -->|"4.1 ConnectionStrings__MatchingDatabase"| Migration
    Migration -->|"4.2 Apply checked-in migrations (EnablePgvector: extension + REINDEX); exit success or failure"| Database
    Operator -->|"5. Apply Matching overlay objects only after Job success; restart pods"| Pod
    Config -->|"5.1 JSON at /app/appsettings.json, envFrom environment, connection Secret"| Pod
    AiSecret -->|"5.2 Set AiRuntime__BaseUrl and AiRuntime__ApiKey"| Pod
    Pod -->|"5.3 Send authenticated HTTPS inference requests"| Laptop["Laptop inference API"]
    Pod -->|"6. Readiness /health/ready: connect + read migration history"| Database
    Pod -->|"6.1 Use-case reads/writes (numbered flow above)"| Database
    Client -->|"7. HTTP localhost:5083 (Swagger, Development-only routes)"| Forward
    Forward -->|"7.1 Tunnel through the Kubernetes API"| Service
    Service -->|"8. Select a ready API endpoint on 8080"| Pod
    Redis["Shared redis:6379 Deployment (with Listings); no PVC or host port"]
    Operator -->|"9. Apply Redis with its Secret, warn and continue on readiness timeout"| Redis
    Pod -->|"9.1 Photo-analysis cache via ConnectionStrings__Redis"| Redis
    Broker["Shared rabbitmq:5672 StatefulSet"]
    Pod -->|"10. Snapshot and draft-analysis consumers poll their queues (see snapshot sequence)"| Broker
```

Missing or malformed AI values stop the helper at arrow 0. A failed migration Job exits
nonzero, is retained for its logs and stops the helper before arrow 5. The Job uses
`backoffLimit: 0`. Startup and liveness call `/health/live`, which runs no checks, so a PostgreSQL outage marks the
pod unready (arrow 6 returns 503) without restarting it. Readiness never runs a mutating
endpoint, the demo seed or a migration. Kubernetes restarts crashed containers and recreates
deleted pods; the PVC survives database pod replacement but not namespace or cluster
deletion. The local overlay sets `matching-environment` to `Development` for Swagger
and the demo endpoints. The photo-analysis cache is the shared Redis
(arrow 9.1), so entries survive API pod replacement. Redis readiness is not part of the
API readiness probe, and a Redis outage only reruns inference. Matching
has no NodePort or Kind host mapping. Its test endpoints do not call Listings.

## Azure staging runtime

[Workload configuration](../../../deploy/azure/workloads/)

```mermaid
flowchart LR
    Listings[Listings API] -->|"1. Internal HTTPS ranking request"| Match[Matching API and workers]
    Broker[Internal RabbitMQ] -->|"2. Draft and listing snapshot deliveries"| Match
    Match -->|"3. Read ranking data and persist projections or retry state"| DB[(Private Matching PostgreSQL and pgvector)]
    Match -->|"4. Fetch the exact revision with the service API key"| Photos[Internal Listings photo app]
    Match -->|"5. HTTPS inference with the AI API key"| Tunnel[Remote AI runtime]
```

## Current model-test interactions

The NMF model tests are unchanged. They construct generated model objects and
round-trip them through temporary XMI files. Runtime code does not reference Modeling.

## Data ownership

Matching owns the search projection, model evidence, automatic pairs and per-report update
versions in its own database. Its workers read authorized photo revisions through Listings.
Listings owns review history and applies current reservations, recoveries and revision-specific
pair rejections to each ranked batch.

## Source references

- [Current state, endpoints and tables](README.md)
- [Test requests](SmartLost.MatchingService.Api/MatchingService.Api.http)
- [Profiling behavior](../../BuildingBlocks/SmartLost.BuildingBlocks.Application/Behaviors/ProfilingBehavior.cs)
  and [profiler](SmartLost.MatchingService.Application/Profiling/MatchingProfiler.cs)
- [Persistence](SmartLost.MatchingService.Infrastructure/Persistence/MatchingDbContext.cs)
  and [migration](SmartLost.MatchingService.Infrastructure/Persistence/Migrations/)
- [Readiness check](SmartLost.MatchingService.Infrastructure/Persistence/MatchingDatabaseHealthCheck.cs),
  [Kubernetes manifests](../../../deploy/kubernetes/base/matching/),
  [migration Job](../../../deploy/kubernetes/migrations/matching-job.yaml) and [helper](../../../k8s.sh)
- [Proposed matching sequence](../../../docs/diagrams/member-5/smartlost-matching-sequence.puml)
- [Proposed matching components](../../../docs/diagrams/member-5/smartlost-matching-components.puml)

## Review notes

- 2026-12-18: the ASP.NET runtime pin refresh patches inherited Ubuntu packages
  during image construction. Matching loads its database, RabbitMQ, photo reader, and AI addresses from runtime configuration.

- The .NET runtime and shared cryptography dependency updates preserve the Matching API, database, worker and inference interactions documented above.

- The Listings approval flow stages both reports as reserved after finder approval.
  The Matching feed integration fixture now creates approvals through a request and
  finder response. Snapshot contracts, consumer routing and ranking are unchanged.

- 2026-12-05: The pgvector integration test compares the upgraded volume's migration
  history with the migrations registered by EF. This changes a test assertion only.
  The database schema diagram still describes the migration call and index rebuild.

- 2026-12-03: Compose publishes the Matching API as `127.0.0.1:8081:8080` and
  PostgreSQL as `127.0.0.1:5434:5432`. Listings still reaches
  `matching-service:8080`, and Matching uses `matching-db:5432` inside the Compose
  network. The Kind and service communication flows still apply.

- 2026-12-03: Kind validates the ignored AI settings before cluster work and supplies
  both values through the required `matching-ai-runtime` Secret. The API calls the real
  inference runtime. Automated tests explicitly compose simulated adapters.

- 2026-12-03: The pgvector unit test now shares one `MapCoordinates` migration ID
  constant for upgrade and rollback SQL generation. The same SQL assertions run
  offline against the EF model, so the runtime diagrams still apply.

- 2026-11-29: CI now filters out the opt-in `BenchmarkExactSearch` from the required
  Matching test run. The change affects test selection only. The HTTP, broker, database
  and inference interactions in the diagrams are unchanged.

- 2026-11-28: Implemented the Listings snapshot projection (new "Listing search snapshot
  projection" sequence; Kubernetes arrow 10). Removed planned arrows 2 and 2.1. The consumer
  uses the new shared BuildingBlocks `RabbitMqQueueConsumer`; the draft-analysis consumer,
  HTTP routes, AI calls, ranking and embedding work are unchanged. Kubernetes enables the
  consumer and binds `smartlost.matching.listing-snapshots`; Compose has no broker, so it stays off.

- 2026-11-28: Matching's database image is now `pgvector/pgvector:0.8.7-pg16-trixie` (digest
  pinned) in Compose, Kubernetes and the integration tests. The `EnablePgvector` migration
  adds the extension and rebuilds indexes (new "Database schema and pgvector" diagram,
  Kubernetes arrow 4.2). The existing `real[]` column, HTTP routes, use-case arrows and
  outgoing calls are unchanged; SQL cosine ranking is listed as planned arrow 4. Root
  Compose changed only for `matching-db`; the Auth and Listings diagrams were reviewed and their
  databases, images and arrows are unchanged.

- 2026-11-21: Replaced the process-local photo-analysis cache with the shared Redis-backed
  `DistributedQueryCache` (arrows 8.2.1–8.4 and Kubernetes 9–9.1; Compose passes
  `ConnectionStrings__Redis`). The outer photo-access check, cache key inputs,
  300-second TTL, success-only storage and uncached suggestions are unchanged. Reviewed
  together with the Auth and Listings diagrams because shared BuildingBlocks and root
  Compose changed.

- 2026-11-20: Added the local Kubernetes flow (arrows 1-8 in "Local Kubernetes
  alternative"): Matching API Deployment/ClusterIP Service, its own PostgreSQL
  StatefulSet/PVC, migration-bundle Job and localhost port-forward. Added
  `/health/live` (no checks) and `/health/ready` (read-only connectivity and migration
  history). Existing use-case, mock-adapter, cache and Compose arrows are unchanged.

- 2026-11-20: Reviewed shared BuildingBlocks `OutboxOptions.MessageTypes` filtering and root
  Compose / Kubernetes additions (`auth-email-worker` in Compose, `auth-outbox-worker` in K8s).
  Matching does not opt into the Outbox processor, SMTP sender or Kubernetes manifests; its
  existing API/AI/database arrows are unchanged.

- 2026-11-18: Reviewed shared BuildingBlocks `IEmailSender` / `SmtpEmailSender`, root Compose
  `mailpit` container, and local Kubernetes Auth/Mailpit manifests plus `./k8s.sh` additions.
  Matching does not register `IEmailSender`, has no Kubernetes manifests yet, and has no
  runtime communication with Mailpit; all existing Matching API/AI/database arrows are unchanged.

- 2026-11-17: Reviewed shared continuous Outbox host and opt-in RabbitMQ transport. Matching does not register this transport and has no RabbitMQ consumer. Listings notifications currently wait in a broker queue; Matching API/AI/database arrows are unchanged.


- 2026-11-17: Reviewed shared Outbox inspection reader/host additions. Matching does not
  register them or adopt Outbox persistence. Existing API/AI mock/database flows remain
  unchanged; no worker, consumer, broker or new outgoing call is introduced here.

- 2026-11-10: MatchingUnitOfWork now inherits shared EfUnitOfWork<MatchingDbContext>; only
  concurrency error mapping remains service-specific. Explicit rollback now discards tracked
  state through the shared adapter. Separate claim/result saves and the AI call outside a
  transaction are unchanged. No Outbox or authorization/runtime service calls are
  added; numbered flows retain their existing behavior.

- 2026-11-09: Root Compose now groups all three APIs and their databases. Listings containers
  were moved from the standalone project while reusing the existing volume as external; fresh
  setups use a managed volume. Only container grouping, network placement and configuration
  paths change. HTTP routes, database ownership, CQRS/worker flows and outgoing service calls
  are unchanged.

- 2026-11-08: added the input-only photo-analysis cache flow (8.1-8.4). The outer query
  still checks photo access on every request, including hits. Suggestions and identity
  remain uncached; no route, persistence ownership, worker, migration or service call
  changes. Tests verify permission rechecks, key isolation, expiry, failures and snapshots.

- 2026-11-08: Enabled shared authorization and caching wrappers alongside profiling. Current
  Development-only requests have neither attribute and still query current eligibility; no
  suggestion results are cached. Database, mock-adapter and profiling arrows are unchanged.
  Matching Domain already references the shared Listings contract; no synchronization endpoint,
  worker or migration is added.

- 2026-11-08: integrated Listings/API/cache with main's Matching runtime and authorization.
  SearchListing and consumers now use the shared Contracts.Listings ListingType, with the
  same Lost/Found values and EF mapping; no migration is required. Matching still enables
  only profiling. Its host PostgreSQL port is 5434 to coexist with Listings on 5433;
  container connections remain matching-db:5432. Current numbered use-case/mock/DB arrows
  and planned real service/AI arrows remain accurate; no new network integration is added.

- 2026-11-08: reviewed the shared attribute-based AuthorizationBehavior added for Auth.
  Matching does not enable that opt-in behavior, so its profiling, persistence, mock-adapter
  and external-interaction arrows remain unchanged.
- 2026-11-08: extracted the outer profiling behavior and generic context/contracts into
  BuildingBlocks, while Matching retains stage/AI decorators. The diagram now labels
  the shared behavior and Infrastructure concurrency mapping. Added deadline/late-result
  handling, attempt-limit recovery and disposable PostgreSQL HTTP regression tests.
  No new service calls, endpoints or schema migration are introduced.

- 2026-11-05: the Dockerfile runtime stage runs `apt-get upgrade` so the image includes Ubuntu
  security fixes newer than `aspnet:10.0` and passes the CI Trivy image gate. Communication is unchanged.
- 2026-11-05: added `GET /api/matching/demo/logs`, backed by a Development-only logging
  provider that copies the last 100 Matching log entries into `RecentLogBuffer`. Added arrows 10.1, 12 and 12.1.
- 2026-11-05: added the API entry point, development test endpoints, Dockerfile and Compose
  services (`matching-db`, `matching-service`), the `matchingservice` database with the
  `InitialCreate` migration, EF repositories, mock photo/AI adapters and the demo seeder.
  The current diagram now includes HTTP, PostgreSQL and mock adapter arrows. The planned
  diagram keeps only the real Listings, worker and AI runtime integrations.
- 2026-11-05: added the runtime Domain entities (reproduced from `matching.ecore`),
  Application use cases, `ProfilingBehavior`, stage/AI profiling decorators and unit tests.
  Domain files are grouped as `Entities/`, `ValueObjects/`, `Enums/`, `Suggestions/` and
  `Errors/`. Application use cases follow Auth's `Commands/<UseCase>/` layout, with
  `Queries/<UseCase>/`, `Contracts/`, `Interfaces/`, `Services/` and `Exceptions/`.
- 2026-10-26: added the independent EmbeddingPreparationTask model, five state values
  and model tests.
- 2026-10-26: added nullable CurrentPhotoId/CurrentPhotoRevision to SearchListing.
- Added the separate NMF model and unit-test flow for SearchListing/ImageEmbedding.

## Photo focus and representation changes

```mermaid
sequenceDiagram
    participant L as Listings
    participant M as Matching
    participant DB as Matching PostgreSQL
    participant AI as Qwen or DINOv3 runtime
    L->>M: 1. Submit authenticated proposal or owner-confirmed crop
    M->>DB: 2. Record durable job and compare selection on confirmation
    M->>DB: 3. Claim a due job with an expiring lease
    M->>L: 4. Get upright original for proposals or rendered crop for confirmation
    M->>AI: 5. Localize or embed, depending on the operation
    M->>DB: 6. Defer 429 by Retry-After or bounded backoff without spending an attempt
    M->>DB: 6.1 Retry inference failures, save proposals, or atomically activate a current crop
    L->>M: 7. Request ranked page
    M->>DB: 8. Rank stored compatible full and active crop representations
    M-->>L: 9. Return ranks or conflict for an old source representation cursor
```

Shared Outbox processor review. Matching consumes broker messages and does not host the
shared Outbox publisher. The updated claim and drain behavior applies to Auth and Listings.

BuildingBlocks rate-limit review. Matching keeps its internal request and response contract. Listings charges the public user budget and caps the number of text batches in each internal request.

A version-1 publication snapshot can also carry a latitude and longitude. Matching stores both with the same sequence check, so a pin-only report remains eligible even when the owner omits the landmark.

Profiling test review. The HTTP tests exercise slow success and a hanging adapter with separate deadlines. The runtime still maps an inference timeout to HTTP 503 with `matching.inference_timed_out`.
