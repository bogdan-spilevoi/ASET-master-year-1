# Listings communication diagrams

Domain implements in-process business behavior. Infrastructure implements EF persistence
and explicit migration tooling. API/Application implement public read queries
through MediatR. Authenticated draft upload and private photo delivery are described below.
Modeling is a separate NMF representation; runtime projects do not reference it.

Owner requests from Angular use the Auth access cookie and browser headers. Listings checks
same-origin metadata and matches the expected account to the signed JWT subject before any owner
operation runs. API clients present a bearer JWT. Private Matching photo reads use the service key.

## Publication verification and metrics

```mermaid
sequenceDiagram
    actor Owner
    participant API as Listings API
    participant Monitor as Publication monitor
    participant DB as Listings PostgreSQL
    participant Prom as Local Prometheus
    Owner->>API: 1. Submit draft publication with expected revision
    API->>DB: 2. Load owned draft inside publication transaction
    DB-->>API: 3. Return current draft revision
    alt Current revision and successful commit
        API->>DB: 4. Commit publication and outbox snapshot atomically
        API->>Monitor: 5. Verify submitted revision against the committed attempt
        API-->>Owner: 6. Return 204
    else Stale revision
        API->>DB: 4. Roll back the attempt
        API->>Monitor: 5. Verify that the stale attempt was rejected
        API-->>Owner: 6. Return 409
    end
    Monitor->>Monitor: 7. Count a validation or emit error event 2230 for a stale commit
    API->>Prom: 8. Export HTTP, database and monitor metrics when enabled
```

Metrics export runs periodically and is outside the publication transaction.

## Public location search

```mermaid
sequenceDiagram
    actor Browser
    participant API as Listings API
    participant DB as Listings PostgreSQL
    Browser->>API: 1. GET open listings with latitude, longitude and radiusMeters
    API->>DB: 2. Filter by spherical distance, then count and page
    API-->>Browser: 3. Matching page or 400 for an incomplete or invalid area
```

## Public report photos

```mermaid
sequenceDiagram
    participant Browser
    participant API as Listings API via Nginx
    participant DB as Listings PostgreSQL
    Browser->>API: 1. Request visible board photos with preview=true
    API->>DB: 2. Read payload by listing ID and Open state
    API->>API: 2.1 Apply orientation and re-encode pixels without uploaded metadata
    API-->>Browser: 3. Upright JPEG preview up to 480 pixels, or 404
    Browser->>API: 4. Open a report and request its full photo
    API->>DB: 5. Check visibility again and read payload
    API->>API: 5.1 Apply orientation and re-encode full-resolution pixels without uploaded metadata
    API-->>Browser: 6. Upright JPEG or PNG in the uploaded format, or 404
    Browser->>API: 7. GET open report details
    API-->>Browser: 8. Return report including authorId
    Browser->>Auth: 9. Look up public author by ID
    Auth-->>Browser: 10. Username and email confirmation flag, or 404
    Browser->>API: 11. Open public profile and GET listings by authorId and page
    API->>DB: 12. Filter by Open state and author before count and pagination
    API-->>Browser: 13. Public page of report summaries
```

## My listings

```mermaid
sequenceDiagram
    actor Owner
    participant Web as SmartLost web
    participant API as Listings API
    participant DB as Listings PostgreSQL
    Owner->>Web: 1. Open Profile or select an owner filter
    Web->>API: 2. GET /api/listings/mine with access cookie, browser marker, expected account and paging
    API->>DB: 3. Count and page by authenticated author and optional filters
    DB-->>API: 4. Matching summaries and total
    API-->>Web: 5. Return private page with revisions, or 401 for missing identity / 400 for invalid filters
    Web->>API: 6. PUT published details or POST withdrawal after confirmation
    API->>DB: 7. Check Open state, owner and revision, commit changes and invalidate unconfirmed matches
    API-->>Web: 8. Return 204 on success or 409 on a stale edit
```

## Catalog metadata refresh

```mermaid
sequenceDiagram
    participant C as Catalog writer
    participant DB as Listings PostgreSQL
    participant R as Catalog snapshot refresh worker
    participant P as Listings Outbox publisher
    participant M as Matching
    C->>DB: 1. Rename category or change broad class, enqueue its stable ID
    R->>DB: 2. Lock next job and read assigned open listings in UUID batches
    R->>DB: 3. Commit newer snapshot sequences, Outbox messages and resume position together
    P->>M: 4. Deliver refreshed search snapshots through RabbitMQ
    M->>M: 5. Update lexical postings and reuse compatible photo vectors
```

## Handover chat

```mermaid
sequenceDiagram
    participant Lost as Lost owner
    participant Found as Found owner
    participant API as Listings API
    participant DB as Listings PostgreSQL
    Found->>API: 1. Approve match
    API->>DB: 2. Commit approval and pair reservation
    Lost->>API: 3. Read updated decision while the report is visible
    Found->>API: 4. Send message with a client ID
    API->>DB: 5. Lock decision, verify both membership and approval, and insert once
    Lost->>API: 6. Read authorized messages with an optional before or after ID
    API->>DB: 7. Check decision and read bounded history
    Lost->>API: 8. Confirm recovery after handover
    API->>DB: 9. Commit recovery and close the decision
    Found->>API: 10. Poll for new messages
    API-->>Found: 11. Return 409 and close the popup
```

Either owner can send or read during the approved handover. Cancellation or invalidation also
ends access. Only the two owners can discover the chat by decision ID.

## Draft publication and manual recovery

```mermaid
sequenceDiagram
    actor Owner as Lost owner
    actor Finder as Found owner
    participant Web as smartlost-web Nginx
    participant API as Listings API and MediatR
    participant DB as Listings PostgreSQL
    Owner->>Web: 0.1 Angular submits listing requests with same-origin URLs
    Web->>API: 0.2 Forward API path, body, access cookie and browser headers
    Owner->>API: 1. GET or PATCH private draft as the authenticated owner, with optional pin and landmark
    API->>DB: 2. Read owned draft or save partial edits at expected revision
    Owner->>API: 2.1 GET owned draft photo from the profile editor
    API->>DB: 2.2 Read bytes by draft ID, author and Draft state
    Owner->>API: 2.3 Alternatively DELETE a draft from Profile
    API->>DB: 2.4 Commit deletion of owned draft with cascading photo and category assignments
    Owner->>API: 3. Publish latest revision
    API->>DB: 4. Validate required fields and commit Open state with Outbox
    Owner->>API: 5. Request a match for the reviewed Lost and Found revisions
    API->>DB: 6. Verify Lost ownership and persist the pending request and Outbox
    Finder->>API: 6.1 Open owned Found report and load incoming requests
    Finder->>API: 6.2 Approve or reject a request
    API->>DB: 6.3 Verify Found ownership and current revisions. Reserve both only on approval
    Owner->>API: 7. Cancel request or confirm recovery after approval and handover
    API->>DB: 8. Release any reservation or commit recovery, Lost closure, finder award and Outbox
    Owner->>API: 9. Alternatively withdraw an owned Open listing
    API->>DB: 10. Close listing and invalidate its outstanding decisions atomically
```

Conflicting writes roll back. Retrying a completed confirmation returns its existing recovery.
## Owner suggestions and review

```mermaid
sequenceDiagram
    actor Owner as Lost owner
    participant L as Listings API
    participant DB as Listings PostgreSQL
    participant M as Matching internal visual search
    participant T as Per-replica thumbnail cache
    participant R as Shared Redis token bucket
    Owner->>L: 0. GET My listings with JWT to reopen an owned Lost report
    L->>DB: 0.1 Read paginated metadata scoped to the JWT owner
    Owner->>L: 1. GET suggestions with JWT and optional cursor
    L->>R: 1.1 After authorization debit listing-suggestions for the JWT subject
    alt Budget depleted or Redis unavailable
        L-->>Owner: 1.2 Return 429 or 503 with Retry-After before any feed read
    else Rate limit admitted
        L->>DB: 2. Check Lost source, ownership, availability and current photo
        alt Source is Found, missing or owned by another user
            L-->>Owner: 2.1 Return 404 before contacting Matching
        else Lost source admitted
            loop While more results are needed and request budget remains
                L->>M: 3. Request ten-item batches within the remaining work budget
                M-->>L: 4. Return visually reranked text batches, scores and a continuation per hit
                L->>DB: 5. Recheck source and Found candidate visibility, 30-day incident window, revisions, decisions and dismissals
            end
            L-->>Owner: 6. Return zero to three results with continuation if candidates remain
        end
    end
    Owner->>L: 7. Fetch a revision-specific thumbnail with JWT
    L->>DB: 8. Recheck pair eligibility and current photos
    L->>T: 8.1 Look up original photo ID, revision and rendering version
    opt Cold cache entry
        L->>DB: 8.2 Read original payload once per key and replica
        L->>T: 8.3 Store rendered thumbnail bytes
    end
    Owner->>L: 9. PUT dismissal with the shown photo IDs and revisions
    L->>DB: 10. Verify pair eligibility and insert owner review idempotently
    Owner->>L: 11. Check suggestion updates with JWT
    L->>R: 11.1 Debit the separate listing-suggestion-updates policy
    L->>DB: 11.2 Check Lost source, ownership, availability and revision
    L->>M: 11.3 Request the current revision's update version with service key
    M-->>L: 11.4 Return the update version
    L->>DB: 11.5 Recheck Lost source, ownership, eligibility and photo revision
    L-->>Owner: 12. Return version so the client can signal additions
```

When a batch contains more visible hits than fit, the public cursor resumes after the
third visible hit using Matching’s opaque ordering cursor. If the ranking configuration, source category, or active representation
changes, Matching rejects the continuation and Listings returns 409. The page reads current data on every request.
A Found incident date can be up to 30 days before the Lost incident date, inclusive.
A Found source or a source owned by another user returns 404 on all suggestion routes.
A stale thumbnail returns 404. Matching errors return 503 and
stale continuations return 409. Browsing does not write review history.
An eligible source with no ready representation returns Pending while work is outstanding
and Failed when current-photo preparation exhausts its attempts.
The updates check returns just a version and has its own rate limit. A newer version can
produce a banner while the owner continues to view the current ranking page.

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
    Owner->>L: 1. After draft upload the Angular editor requests traits and embedding with JWT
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

## Current local container flow

```mermaid
flowchart LR
    Compose["Root docker-compose.yml (shared project)"]
    Build["API Dockerfile: locked restore / Release publish"]
    Settings["Ignored root .env (PostgreSQL password / volume adoption)"]
    ApiSettings["Ignored appsettings.Docker.json"]
    API["Non-root listings-service:8080"]
    DB[("listings-db:5432 / existing named volume")]
    Client["Host browser / HTTP client"]
    Tools["Host EF CLI / optional seed.sh"]
    Seed["One-off API image: SeedData:Only=true"]
    Redis[("redis:6379 (internal, shared with Matching; no host port)")]
    Compose -->|"1. Build with repository-root context; exclude local settings"| Build
    Settings -->|"2. Supply PostgreSQL container password"| Compose
    ApiSettings -->|"2.1 Read-only bind at /app/appsettings.json; API connection and seed settings"| API
    Compose -->|"3. Wait for PostgreSQL health before API startup"| DB
    Compose -->|"4. Start API in Development; seed disabled"| API
    Client -->|"5. HTTP localhost:5081 to container:8080; Swagger and public GETs"| API
    API -->|"6. EF reads over Compose network using listings-db:5432"| DB
    Tools -->|"7. Explicit migration / optional seed through localhost:5433"| DB
    Compose -->|"8. Optional run --rm --no-deps with seed-only argument"| Seed
    Seed -->|"9. Transactional idempotent fixtures, then exit without HTTP"| DB
    Settings -->|"10. REDIS_PASSWORD: Redis requirepass and ConnectionStrings__Redis"| Compose
    API -->|"10.1 Category cache read/write, TTL 300 s, keys smartlost:listings:development:"| Redis
```

The root Compose file groups Auth, Listings and Matching and their own databases.
Listings retains its database/volume; the existing local volume is adopted as external,
while fresh setups create a managed volume. `up listings-db` starts only its database;
host port 5081 is bound to loopback. A local dotnet
API and the container cannot bind that port simultaneously. No Auth/Matching network
calls are introduced. API/Compose startup never applies migrations; database health is
not schema readiness. Database read errors follow the existing HTTP 500 path, without a
new query retry policy. Both services use `restart: unless-stopped` for process exits;
one-off seed failures exit nonzero for manual correction/retry. The category cache lives
in the internal `redis` service (arrow 10.1). The API starts without waiting for Redis
health, and while Redis is unavailable each request reads PostgreSQL once. Restarting the
API keeps cached entries; restarting Redis clears them. Stop/down preserve database data unless volume
removal is explicitly requested; adopted external volumes survive even `down --volumes`.
Cloud deployment remains inactive.

## Local Kubernetes alternative

The checked-in [local Kubernetes runbook](../../../deploy/kubernetes/README.md) covers
Auth, Listings and Matching. This diagram shows only Listings. Root Compose remains
an alternative; its PostgreSQL volume is not adopted.

```mermaid
flowchart LR
    Operator["Developer / kubectl or k8s.sh in explicit Kind local context"]
    Build["Existing API Dockerfile: runtime + opt-in migrations target"]
    Images["Kind node image store"]
    Config["ConfigMap JSON + local credentials Secret"]
    Migration["Explicit EF bundle Job"]
    Service["listings-service:80 / local NodePort:30081"]
    Pods["Deployment: 3 API pods on :8080"]
    Inspector["Deployment: 1 Publish Outbox worker; no port"]
    Broker["Headless rabbitmq:5672 / one broker pod"]
    BrokerStorage[("PVC: rabbitmq-data-rabbitmq-0")]
    Database["Headless listings-db:5432 / one PostgreSQL pod"]
    Storage[("PVC: database-data-listings-db-0")]
    Client["Browser / HTTP client"]
    HostPort["Kind loopback mapping: localhost:5082 to node:30081"]
    Operator -->|"1. Build API and migration images"| Build
    Build -->|"2. Load images before pod creation"| Images
    Operator -->|"3. Create namespace, Secret, DB Service and StatefulSet"| Database
    Database -->|"3.1 Initialize or reopen PostgreSQL data"| Storage
    Config -->|"3.2 PostgreSQL password"| Database
    Operator -->|"4. Run migration Job after DB readiness; wait for completion"| Migration
    Config -->|"4.1 Connection environment for migration bundle"| Migration
    Migration -->|"4.2 Apply checked-in schema; exit success or failure"| Database
    Operator -->|"5. Apply local overlay after successful migration"| Pods
    Config -->|"5.1 JSON mount + connection environment; seed off"| Pods
    Pods -->|"6. EF reads + uncached list readiness probe"| Database
    Client -->|"7. HTTP localhost:5082; no port-forward"| HostPort
    HostPort -->|"7.1 NodePort 30081; local Service override"| Service
    Service -->|"8. Select ready API endpoints on port 8080"| Pods
    Operator -->|"9. Optional seed-only process in one API pod"| Pods
    Pods -->|"9.1 Explicit fixture transaction; no schema migration"| Database
    Operator -->|"10. Start Publish host after migration and broker startup"| Inspector
    Config -->|"10.1 Connection/Rabbit Secrets + JSON as outboxsettings.json"| Inspector
    Inspector -->|"10.2 Claim due rows and record outcomes; wait after idle or failure"| Database
    Inspector -->|"11. Persistent mandatory publish; wait for confirm"| Broker
    Broker -->|"11.1 Store durable notifications and draft-analysis requests"| BrokerStorage
    Redis["Shared redis:6379 Deployment; no PVC or host port"]
    Operator -->|"12. Apply Redis with its Secret, warn and continue on readiness timeout"| Redis
    Pods -->|"12.1 Category cache read/write via ConnectionStrings__Redis, shared by all 3 pods"| Redis
```

Migration Job failures exit nonzero and require explicit correction/recreation (no
automatic retry). API/database process crashes are restarted by Kubernetes; pod deletion
is reconciled by their controllers. The API readiness query fails when PostgreSQL/schema
is unavailable, removing that pod from normal Service traffic; TCP liveness does not
restart the API merely because the database is down. Application query retry behavior
is unchanged. The singleton database is unavailable during pod replacement and is not HA.
The PVC survives database pod replacement/StatefulSet deletion, but namespace or Kind
cluster deletion destroys this local data. The category cache is the shared Redis
(arrow 12): after optional seeding, wait for the TTL or delete the `smartlost:listings:*`
keys if an empty category result was cached. A Redis outage only costs one database read
per request.
The Publish worker adds an outgoing AMQP connection and retries failed deliveries through
the shared processor. No HTTP route or cloud workflow is added. Worker readiness indicates
a running host, not successful DB/broker delivery. Startup does not migrate or seed
automatically. Swagger is Development-only.
The base API Service remains ClusterIP; the local overlay alone adds NodePort 30081.
The Kind node publishes Listings on loopback port 5082 and Auth on port 5080.
Matching uses port-forwarding and each database stays internal. Changing Kind mappings requires node recreation and
database backup/restore; applying the Service patch alone does not publish a host port.

## Azure staging runtime

[Workload configuration](../../../deploy/azure/workloads/)

```mermaid
flowchart LR
    Frontend[Public Nginx] -->|"1. Listing routes via internal HTTPS"| Listings[Listings API]
    Listings -->|"2. Listing state, photo data and outbox"| DB[(Private Listings PostgreSQL)]
    Listings -->|"3. Cache and suggestion budgets"| Redis[Internal Redis]
    Listings -->|"4. Internal suggestion query"| Matching[Matching API]
    Matching -->|"5. Authenticated photo read via internal port 8082 listener"| Photos[Listings photo app]
    Photos -->|"6. Read the requested photo revision"| DB
    Worker[Listings outbox worker] -->|"7. Claim, complete or retry deliveries"| DB
    Worker -->|"8. Publish snapshots and wait for confirmation"| RabbitMQ[Internal RabbitMQ]
```

## Current NMF modeling flow

Solid numbered arrows describe local modeling tools and tests, not a running service.

```mermaid
flowchart LR
    Ecore["listings.ecore"]
    NMF["Pinned ecore2code"]
    ModelTypes["Modeling: generated NMF ModelElements"]
    ModelTests["ListingsModelTests / ModelRepository"]
    XMI[("Sample / temporary XMI")]
    Ecore -->|"1. Generate NMF representation"| NMF
    NMF -->|"1.1 Write Modeling C# and NMeta"| ModelTypes
    ModelTests -->|"1.2 Inspect / mutate model objects"| ModelTypes
    ModelTests -->|"1.3 Load / save / reload"| XMI
```

NMF maintains structural opposites, containment and notifications for model/XMI work.
Domain/Entities and Domain/Enums are maintained manually. There is no Domain generation
or runtime conversion of NMF instances. DomainStructureTests reads Ecore only to check
that the manually maintained Domain fields, enums/defaults and encapsulation remain
consistent with the modeled structure; it does not generate files.

## Current public HTTP read and category-cache flow

```mermaid
flowchart LR
    Client["HTTP client"]
    API["Categories / Listings controller"]
    Validation["MediatR: Profiling + ExceptionToResult + Authorization + Validation"]
    Aspect["CachingBehavior: inspect CacheableQueryAttribute"]
    Cache["Singleton IQueryCache / DistributedQueryCache"]
    Redis[("Redis: smartlost:listings:<env>:... (process-local store without ConnectionStrings:Redis)")]
    Handler["Query handler"]
    Port["IListingsReadStore / EF projection"]
    DB[("Listings PostgreSQL")]
    Result["Typed Result / HTTP adapter"]
    Client -->|"1. GET categories, filtered listings or details"| API
    API -->|"1.1 Categories: read catalog version for the cache key"| DB
    API -->|"2. Bind input; send query and cancellation"| Validation
    Validation -->|"3. Valid query"| Aspect
    Validation -->|"3.1 Invalid query: HTTP 400"| Result
    Aspect -->|"4. Categories: typed/parameter key, TTL 300 seconds"| Cache
    Aspect -->|"4.1 Unmarked list/detail: call next directly"| Handler
    Cache -->|"4.2 Read scoped key"| Redis
    Cache -->|"5. Readable unexpired hit: deserialized read-only snapshot"| Result
    Cache -->|"5.1 Miss, expired or unreadable: await stripe, reread, invoke next"| Handler
    Cache -->|"5.2 Redis unavailable: invoke next once; skip write"| Handler
    Handler -->|"6. Read DTOs / filtered page / Open detail"| Port
    Port -->|"7. SELECT AsNoTracking; filter/sort/project/paginate"| DB
    DB -->|"8. Selected values"| Handler
    Handler -->|"9. Categories: freeze DTO list; return to cache"| Cache
    Cache -->|"9.2 Store only non-cancelled success; 300-second absolute expiry; failures logged, not thrown"| Redis
    Handler -->|"9.1 Return Result; missing/hidden detail maps to 404"| Result
    Result -->|"10. HTTP 200 DTOs or ProblemDetails"| Client
```

Model-binding failures return HTTP 400 before MediatR. Validators run before cache
lookups, including hits. Only GetCategoriesQuery is annotated; unmarked listing/detail
queries always query current Open-only data. Missing, Draft and Closed details remain
indistinguishable (404). Read DTOs exclude private BlobKey and mutable Domain entities.

DistributedQueryCache stores versioned JSON envelopes with an absolute TTL in Redis when
`ConnectionStrings:Redis` is set, and in a process-local store otherwise. Within one
process, same-key concurrent misses populate once, and 32 bounded miss-lock stripes
coordinate them. Replicas are not coordinated with each other. Hits skip the handler/read
store. Failure Results, thrown exceptions and cancellation are not stored. Cancelled
waiters do not cancel another request's population. Unreadable entries and Redis outages
run the handler once and never fail the request. GetCategoriesQueryHandler returns a
read-only snapshot of immutable CategoryDto records, and hits come back as read-only lists. Catalog creation, enrichment and synonym merges increment the version in their database transaction. Subsequent reads use the new version across replicas.

Read requests do not write, start an application transaction or call Auth/Matching/Blob
Storage. Cancellation reaches EF on misses; unexpected exceptions use the shared generic
HTTP 500 handler. Debug cache hit/miss logs identify the query type without parameter
values. See [cache implementation and AOP explanation](../../../docs/QUERY_CACHING.md).

## Current optional development seed flow

```mermaid
flowchart LR
    Startup["API startup"]
    Script["seed.sh / dotnet run --SeedData:Only=true"]
    Gate["Development AND seed requested"]
    Seeder["ListingsDevelopmentSeeder"]
    Domain["Domain factories / lifecycle methods"]
    DB[("Existing migrated Listings database")]
    Exit["Seed-only: exit without starting HTTP"]
    Startup -->|"1. Check explicit opt-in"| Gate
    Script -->|"1.1 Start API entry point in Development seed-only mode"| Gate
    Gate -->|"2. Create scoped seeder"| Seeder
    Seeder -->|"3. Reuse categories / author-title fixtures"| DB
    Seeder -->|"4. Build missing fictional records"| Domain
    Seeder -->|"5. Shared EF unit of work: save entities + Outbox metadata, then commit"| DB
    Seeder -->|"6. SeedData:Only=true: dispose application and exit"| Exit
```

The default is no seed. Outside Development, SeedData:Enabled is ignored. Seeding does not
create/migrate a database or upload an image; one fixture carries photo metadata only.
The separate SeedData:Only flag requests seeding even when SeedData:Enabled is false;
it is rejected outside Development before any seed writes. seed.sh uses the existing
API connection settings and finishes without opening an HTTP listener. Startup-enabled
seeding instead continues into the regular read API. In either mode, newly seeded categories advance the version read by every API replica.
Repeated sequential runs preserve existing fixture records. Read endpoints expose the
four Open samples; Draft/Withdrawn fixtures remain hidden. Canonical local connection
settings now live beside the API; Infrastructure links that same file for EF CLI.
Newly created published fixtures generate notification rows; unchanged seed reruns do
not recreate historical events. Outbox event cleanup occurs after the seed transaction commits.

## Current Outbox persistence, inspection and RabbitMQ delivery

```mermaid
flowchart LR
    Caller["Seeder / Domain persistence caller"]
    Domain["ListingChanged / MatchDecisionChanged"]
    Mapper["ListingsOutboxEventMapper"]
    Context["ListingsDbContext : shared OutboxDbContext"]
    DB[("Listings PostgreSQL: business tables + OutboxMessages")]
    Worker["Listings Worker / shared OutboxInspectionService"]
    Reader["Scoped EfOutboxReader: AsNoTracking"]
    Logs["Metadata-only logs"]
    Caller -->|"1. Execute Domain methods"| Domain
    Caller -->|"2. Save through EF / managed unit of work"| Context
    Context -->|"2.1 Map tracked domain notifications before saving"| Mapper
    Domain -->|"2.2 Stable event ID/time; ListingChanged carries the search state at its sequence"| Mapper
    Mapper -->|"2.3 listings.listing.search-snapshot v1 or decision metadata v1; unknown local events ignored"| Context
    Context -->|"3. Commit business rows + Outbox rows atomically"| DB
    Context -->|"3.1 Clear captured domain events after successful commit"| Domain
    Worker -->|"4. Every 10 seconds create/dispose a fresh scope"| Reader
    Reader -->|"4.1 SELECT oldest 20 pending rows; no claims or updates"| DB
    Reader -->|"4.2 Immutable envelopes"| Worker
    Worker -->|"5. Count, message ID, type and schema version; no payload"| Logs
```

Implicit saves use EF's transaction; explicit event saves require the shared unit of work.
Unmanaged/ambient boundaries are rejected before staging. Failure rolls back business
and Outbox changes; rollback retains domain events on entity references and discards
tracked state. Inspection filters out processed/dead-lettered rows but may show leased
or deferred-retry messages. It never changes attempts, leases, processing timestamps or
errors. Repeated polls can log the same oldest batch. Inspect is the local default;
Publish is selected in Kubernetes and follows the separate flow below. Listing messages are
complete search snapshots; decision messages remain notification metadata. Migrations do not
backfill earlier changes; the separate Backfill mode below does.

```mermaid
flowchart LR
    Worker["Listings Worker: Publish / shared continuous host"]
    Processor["Scoped shared OutboxProcessor"]
    DB[("Listings-owned OutboxMessages")]
    Publisher["Shared RabbitMqOutboxPublisher"]
    Broker["RabbitMQ topic exchange smartlost.events"]
    Queue[("Durable smartlost.listings.notifications queue / PVC")]
    SnapshotQueue[("Durable smartlost.matching.listing-snapshots queue")]
    Worker -->|"1. Open a scope immediately after a full success or after the idle/failure interval"| Processor
    Processor -->|"2. Select due IDs, then atomically claim one row and return its envelope and lease"| DB
    Processor -->|"3. Stable envelope ID and versioned payload"| Publisher
    Publisher -->|"3.1 Lazy durable topology; persistent mandatory publish"| Broker
    Broker -->|"3.2 Route listings.* (decision metadata)"| Queue
    Broker -->|"3.3 Route listings.listing.search-snapshot to Matching"| SnapshotQueue
    Broker -->|"4. Confirm or return/nack/disconnect"| Publisher
    Publisher -->|"4.1 Awaited success or exception"| Processor
    Processor -->|"5. Confirm: ProcessedOn; failure: retry/dead letter; clear lease"| DB
```

`ProcessedOn` means broker acceptance, not consumer application. Matching consumes draft-analysis requests on its dedicated queue. Failures retry with backoff, up to 8 attempts, then remain dead-lettered in
PostgreSQL; automatic replay is not implemented. Expired claims can be recovered. A crash
after confirm before DB update can duplicate an ID, and retries do not guarantee ordering.
Matching applies a snapshot only when its change sequence is newer, so duplicates and late
snapshots do not change its projection (see the [Matching diagram](../Matching/COMMUNICATION.md)).

## Current listing search snapshots

Every change that advances a published listing's `ChangeSequence` stages one snapshot for that
listing in the same transaction. Solid arrows are implemented.

```mermaid
sequenceDiagram
    actor Owner
    participant H as Lifecycle command handler
    participant D as Listing / MatchDecision / Recovery
    participant DB as Listings PostgreSQL
    participant W as Listings worker (Publish)
    participant R as RabbitMQ
    Owner->>H: 1. Publish, withdraw, accept, cancel or confirm recovery
    H->>DB: 1.1 Load listings with photo and categories (AutoInclude)
    H->>D: 2. Change state, reserve/release/consume availability
    D->>D: 2.1 Advance ChangeSequence of each affected listing and capture its search state
    H->>DB: 3. Commit business rows and one snapshot row per sequence advance
    W->>DB: 4. Claim due Outbox rows
    W->>R: 5. Publish listings.listing.search-snapshot v1 with confirms
    W->>DB: 6. Mark ProcessedOn after the broker confirms
```

| Change | Snapshots staged |
| --- | --- |
| Publication | The listing, `Eligible = true` |
| Content, photo or category edit of an Open listing | The listing, current eligibility |
| Acceptance (reservation) | Lost and Found, both `Eligible = false` |
| Cancel acceptance (release) | Lost and Found, both eligible again if Open |
| Withdrawal | The listing (`Eligible = false`), then every counterpart of its invalidated decisions; an accepted counterpart is released |
| Recovery confirmation | Lost (Closed) and Found (consumed), both `Eligible = false` |

Drafts never stage snapshots. A rolled-back command stages nothing. A failed concurrency
check on either listing rolls back the whole change, so committed sequences per listing are
consecutive and match the state each snapshot carries.

```mermaid
flowchart LR
    Operator["Operator: Worker:Mode=Backfill (dotnet run or kubectl exec)"]
    Backfill["ListingSnapshotBackfill"]
    DB[("Listings PostgreSQL")]
    Publisher["Running Publish worker"]
    Operator -->|"1. Start a finite process"| Backfill
    Backfill -->|"2. Keyset page published listings by ID and positive change sequence"| DB
    Backfill -->|"3. Each page SELECT includes photo and categories"| DB
    Backfill -->|"4. One parameterized bulk INSERT per page; deterministic IDs; ON CONFLICT DO NOTHING"| DB
    Backfill -->|"5. Log counts, stop; exit code 1 on failure"| Operator
    Publisher -->|"6. Deliver the rows like any other snapshot"| DB
```

A withdrawal that commits during a backfill has a higher sequence than the state the backfill
read, so Matching keeps the withdrawal. Reruns stage only listings whose sequence changed.
One classic broker/queue with a PVC is persistent but not highly available.

## Current development API documentation flow

```mermaid
flowchart LR
    Browser["Browser / IDE launch profile"]
    UI["Development-only Swagger UI /swagger"]
    Document["Development-only /openapi/v1.json"]
    API["Public GET controllers"]
    Browser -->|"1. Open local Swagger page"| UI
    UI -->|"2. Load SmartLost Listings API v1 metadata"| Document
    UI -->|"3. Try categories, listing list or detail GET"| API
    API -->|"4. Existing CQRS/cache/read flow; return DTO or ProblemDetails"| Browser
```

Swagger UI and OpenAPI are not registered outside Development. No JWT authorization or
public seed endpoint is introduced; the existing three public read routes are unchanged.

## Current Domain behavior

```mermaid
flowchart LR
    Caller["Listings application handlers / behavior tests"]
    Listing["Listing aggregate"]
    Children["Photo / ListingCategory entities"]
    Catalog["Category aggregate"]
    Guards["Domain rules + shared Guard"]
    Decision["MatchDecision aggregate"]
    Recovery["Recovery.Confirm"]
    Award["CredibilityEntry"]
    Events["In-memory aggregate domain events"]
    Caller -->|"1. Create / edit / publish / withdraw"| Listing
    Listing -->|"1.1 Validate actor, revision, state and values"| Guards
    Listing -->|"1.2 Attach / detach owned dependents; maintain FK IDs"| Children
    Children -->|"1.3 Reference shared category by ID and navigation"| Catalog
    Listing -->|"1.4 Advance published sequence; record ListingChanged"| Events
    Caller -->|"2. Suggest / accept / reject / cancel / invalidate"| Decision
    Decision -->|"2.1 Validate pair, owner and reviewed revisions"| Guards
    Decision -->|"2.2 Advance both listing sequences"| Listing
    Decision -->|"2.3 Record MatchDecisionChanged"| Events
    Caller -->|"3. Confirm accepted current pair"| Recovery
    Recovery -->|"3.1 Validate everything before graph mutation"| Guards
    Recovery -->|"3.2 Create one linked finder award"| Award
    Recovery -->|"3.3 Confirm decision and link recovery"| Decision
    Recovery -->|"3.4 Close Lost; advance both sequences"| Listing
```

Guard failures throw `DomainException`; validation occurs before existing graph changes.
The application returns the stored recovery on a repeated confirmation. It uses the authenticated
subject, checks reservations and consumed Found listings, and commits all changed roots, the
award and the service-owned Outbox within the transaction. The worker delivers staged events.

## Current Infrastructure and explicit migration flows

Solid numbered arrows are implemented calls, exercised by CLI commands and tests.
The API uses this same context for read queries; CLI commands remain independent of HTTP startup.

```mermaid
flowchart LR
    CLI["dotnet ef / design-time commands"]
    Factory["ListingsDbContextFactory"]
    Settings["JSON / environment / forwarded arguments"]
    DI["AddListingsPersistence"]
    Context["ListingsDbContext + domain and shared Outbox configurations"]
    Migration["InitialCreate / AddListingsOutbox / snapshot"]
    DB[("Listings-owned PostgreSQL")]
    Tests["DomainEfCompatibilityTests / ListingsPersistenceTests"]
    SQLite[("Isolated SQLite in-memory database")]
    Integration["Listings migration integration tests"]
    Domain["Conventional Domain entities"]
    CLI -->|"1. Create design-time context without API startup"| Factory
    Factory -->|"1.1 Load connection settings; explicit missing file fails"| Settings
    Factory -->|"1.2 Configure Npgsql"| Context
    CLI -->|"1.3 Inspect model or generate SQL offline"| Migration
    CLI -->|"1.4 Explicit database update"| Context
    Context -->|"1.5 Apply versioned schema / record history"| DB
    DI -->|"2. Register scoped context; require nonblank connection"| Context
    Tests -->|"3. Assert mapping, migration drift and scoped configuration"| Context
    Context -->|"3.1 Relational round trips in unit tests"| SQLite
    Integration -->|"4. Apply checked-in migration in disposable PostgreSQL 16 / 17"| Context
    Integration -->|"4.1 Invoke Domain operations and save"| Domain
    Context -->|"4.2 Insert / update / delete / materialize graph"| DB
    Context -->|"4.3 Materialize private setters and collection fields"| Domain
    Integration -->|"4.4 Roll back to zero and reapply"| Context
```

The test/CLI databases are explicitly chosen: integration containers use isolated databases
and random host ports, while the optional database-only Compose uses localhost:5433.
The root Auth database/Compose stack is unchanged. Offline model/script commands do not
connect to a database. DI registration does not open connections or run migrations;
API and Compose startup do not apply them automatically. Only explicit Development seed
opt-in writes fixture data during API startup; it does not migrate the schema.

Listing Revision/ChangeSequence and decision State protect optimistic writes. Stale saves
are mapped to a conflict by ListingsUnitOfWork. No
application retry orchestration is wired. Physical FKs stay inside Listings; Auth user IDs
are logical references. Photo/assignment deletion cascades; historical/shared references
restrict deletion. DomainEvents are ignored as mapped columns; selected notifications
are staged in Outbox and cleared after commit. Inspect mode does not deliver them;
Publish sends metadata notifications to RabbitMQ.
See [Infrastructure commands/configuration](SmartLost.ListingsService.Infrastructure/README.md)
and the [verification report](../../../docs/LISTINGS_EF_COMPATIBILITY.md).

## Publication and future Matching integration

```mermaid
flowchart LR
    Client -->|"1. Publish owned draft"| Listings
    Listings -->|"1.1 Resolve reviewed name or alias, attach category and advance catalog version on change"| Catalog[("Listings DB, same publication transaction")]
    Listings -->|"2. Save Open listing and metadata notification"| DB[(Listings PostgreSQL)]
    Worker -->|"3. Read Outbox and publish listing change"| RabbitMQ
    DB -->|"3.1 Return pending notifications"| Worker
    RabbitMQ -.->|"4. Planned projection updates and opposite-type candidate ranking"| Matching
```

Publication stages a search snapshot without waiting for inference. Matching consumes the snapshot and schedules any required embedding using the existing authenticated photo route.
The separate draft-analysis flow above handles explicit requests to process the current photo.

## Source references

- [Service state](README.md), [Domain behavior](SmartLost.ListingsService.Domain/README.md)
- [NMF modeling](SmartLost.ListingsService.Modeling/README.md), [manual Domain entities](SmartLost.ListingsService.Domain/Entities/)
- [Model, Domain and persistence tests](../../../tests/Listings/SmartLost.ListingsService.UnitTests/README.md)
- [Proposed publication activity](../../../docs/diagrams/member-4/smartlost-publication-activity.puml)

## Review notes

- 2026-12-18: the ASP.NET runtime pin refresh patches inherited Ubuntu packages
  during image construction. Listings loads its API, photo retrieval, database, and Outbox connections from runtime configuration.

- The .NET runtime and shared cryptography dependency updates preserve the Listings API, database, worker and Matching interactions documented above.

- 2026-12-03: Reviewed the loopback bindings for Auth and Matching in root Compose.
  The Listings host routes still use `127.0.0.1:5081` and `127.0.0.1:5433`, and
  analysis still calls `matching-service:8080` over the Compose network.

- 2026-11-28: Listings now stages a version-1 `listings.listing.search-snapshot` for every
  change sequence of every affected published listing (Outbox flow arrows 2.2–2.3, RabbitMQ
  arrows 3–3.3, new snapshot sequence and backfill diagrams). It replaces the
  `listings.listing-changed` metadata message. `Listings.MatchingAvailability` records
  reservations and recoveries for eligibility. The worker gains a finite Backfill mode. Shared
  BuildingBlocks gained the RabbitMQ queue consumer that Matching uses; Listings does not
  consume messages. Draft analysis, photo reads and public routes are unchanged.

- 2026-11-28: Reviewed the root Compose change that moves only `matching-db` to the pinned
  `pgvector/pgvector:0.8.7-pg16-trixie` image. `listings-db` stays `postgres:16-alpine` with
  its own volume, port 5433 and migrations; Listings has no pgvector and does not read
  Matching's database. Photo reads and analysis calls to Matching are unchanged, so all
  Listings arrows are unchanged.

- 2026-11-21: Replaced the in-memory query cache with the shared Redis-backed
  `DistributedQueryCache`. Added Redis arrows to the Compose (10, 10.1), Kubernetes
  (12, 12.1) and category-cache (4.2, 5–5.2, 9.2) flows. Cached query, TTL, key inputs,
  success-only storage and validation-before-cache are unchanged. The worker and migration
  Job do not use Redis. Reviewed together with the Auth and Matching diagrams because
  shared BuildingBlocks and root Compose changed.

- 2026-11-20: The shared local overlay now also renders Matching. `./k8s.sh deploy listings`
  applies only overlay objects without the `smartlost/service=matching` label, so Listings
  rollout, migration, NodePort 5082 and AMQP arrows are unchanged. Matching runs in its own
  objects and database and adds no Listings call, queue consumer or host mapping.

- 2026-11-20: Reviewed shared BuildingBlocks `OutboxOptions.MessageTypes` filtering and root
  Compose / Kubernetes additions (`auth-email-worker` in Compose, `auth-outbox-worker` in K8s).
  Listings leaves `OutboxOptions.MessageTypes` null so its worker behavior, database ownership,
  RabbitMQ topology, API routes and `./k8s.sh` Listings flows remain unchanged.

- 2026-11-18: Reviewed shared BuildingBlocks `IEmailSender` / `SmtpEmailSender`, root Compose
  `mailpit` container, and local Kubernetes Auth/Mailpit manifests plus `./k8s.sh` targets.
  Listings does not register `IEmailSender`, does not communicate with Mailpit or Auth at
  runtime, and preserves its API/database/RabbitMQ/worker arrows. `./k8s.sh deploy` with no
  argument now defaults to `all`, while `./k8s.sh deploy listings` and `listings-nodeport`
  (`30081` -> `5082`) preserve existing Listings cluster behavior.

- 2026-11-17: Split Program construction and execution so seed-only tests can own the
  application's lifetime without WebApplicationFactory's deferred-start/disposal race.
  HTTP tests still execute Main. Current seed, persistence and HTTP arrows are unchanged:
  Production rejects SeedData:Only before writes; Development seed-only exits without HTTP.

- 2026-11-17: Added the root local k8s.sh helper around the existing build/load, migration,
  infrastructure, rollout, logs and stop operations. Updated the operator label; runtime
  API/DB/AMQP arrows and contracts are unchanged. Migration generation remains local;
  the helper refuses to replace active Jobs and does not activate CI/cloud deployment.

- 2026-11-17: RabbitMQ Publish mode uses shared continuous delivery and a separate shared
  transport. Added confirmed publishing/retry/queue arrows; reviewed every service diagram.
  No Matching consumer, new HTTP endpoint or schema migration was added by this step.

- 2026-11-17: Added AddListingsOutbox, shared event-save integration and Listings' continuous
  read-only inspection host/Deployment. Updated seed, Kubernetes and persistence arrows;
  added the current Outbox diagram. No broker, publisher, delivery claims or new HTTP
  mutation endpoint is introduced. Auth/Matching diagrams were reviewed for shared changes.

- 2026-11-17: Replaced Listings' temporary Kubernetes port-forward access with a local-only
  NodePort/Kind mapping on 5082. Updated arrows 7-8; the base Service stays ClusterIP.
  No other service is exposed, and the API/query/seed/database ownership flows are unchanged.

- 2026-11-17: Added the local Kubernetes hosting alternative, ConfigMap/Secret inputs,
  separate migration target/Job, real-read readiness, explicit seed and PVC/recovery paths
  above. Existing HTTP/CQRS contracts, database ownership and planned integration arrows
  remain unchanged; no RabbitMQ or Outbox is implemented. Both runtime targets now pin
  ASP.NET 10.0.15 after image scanning identified three vulnerabilities in 10.0.14;
  application routes and communication are unchanged by the runtime patch.

- 2026-11-10: Reviewed shared EF transaction/Outbox extraction. Listings keeps a normal
  DbContext and its read-only queries; it does not opt into the Outbox base or transaction
  behavior. Numbered API/cache/EF/seed/container flows and database ownership are unchanged.

- 2026-11-09: Root Compose now groups all three APIs and their databases. Listings containers
  were moved from the standalone project while reusing the existing volume as external; fresh
  setups use a managed volume. Only container grouping, network placement and configuration
  paths change. HTTP routes, database ownership, CQRS/worker flows and outgoing service calls
  are unchanged.

- 2026-11-09: switched API configuration to a read-only appsettings.Docker.json bind,
  matching Auth/Matching. Flow 2 now supplies only the PostgreSQL password and flow 2.1
  supplies API settings from JSON. Database credentials must match between files; the
  existing database volume is unchanged. Runtime routes, CQRS/cache, migration and seed
  flows are unchanged. Docker settings are excluded from build/publish output.

- 2026-11-08: Enabled shared profiling and the authorization wrapper alongside category caching.
  Current public reads have no authorization attribute, so their routes and database/cache
  arrows are unchanged. Profiling surrounds every MediatR operation; category cache hits still
  follow authorization/validation checks.

- 2026-11-08: integrated main's Matching runtime and Auth authorization without losing
  the Listings cache path. Shared registration now supports profiling, authorization and
  caching together; Listings still enables only caching. Matching's separate host database
  port is now 5434, leaving Listings on 5433. Current HTTP/cache/EF/seed arrows are unchanged;
  there are still no real Listings-to-Matching calls.

- 2026-11-08: runtime entities, DTOs, filters and JSON enum conversion now use
  `SmartLost.Contracts.Listings.ListingType` instead of a local Domain enum. Stable
  Lost/Found values, database mapping and HTTP representation are unchanged. Existing
  HTTP/CQRS/cache/EF arrows still apply; no outgoing service interaction is added.
  NMF tests compare their independent enum to the shared contract.

- 2026-11-08: shared cache expiration lookups no longer remove by key after reading an
  old entry. Concurrent expired category requests recheck under the existing stripe
  and reuse a refresh already completed by another caller. The current cache flow,
  routes, database ownership and failure/cancellation arrows remain unchanged; no new
  service calls or retries were added.

- 2026-11-06: the API runtime Dockerfile now patches/version-checks inherited Ubuntu
  APT packages for USN-8996-1 using HTTPS sources and pins the final ASP.NET runtime to
  patched version 10.0.14. The existing build arrow includes
  this OS maintenance; runtime ports/settings, CQRS/cache/EF arrows, seeding and data
  ownership are unchanged. No new runtime communication or retries were introduced.

- 2026-11-04: added a non-root, digest-pinned API Dockerfile and optional Compose override
  beside the existing database-only stack. New arrows cover image build, runtime settings,
  health ordering, loopback HTTP mapping, internal database DNS and image-based seeding.
  CQRS/cache/data-ownership arrows are unchanged; only the API host placement changes.

- 2026-11-04: enabled attribute-driven cache only on GetCategoriesQuery, with optional
  shared Application behavior and process-local Infrastructure backend. The public flow
  now shows hit/miss branches, expiration, cancellation/failure behavior and unchanged
  uncached list/detail reads. New tests count actual EF SELECTs and control the clock.

- 2026-11-04: renamed the four Application read contracts to CategoryDto, PhotoDto,
  ListingSummaryDto and ListingDetailsDto and moved them to Application/Dtos. Query,
  handler, read-store and controller references use the same renamed types. Numbered
  communication arrows are unchanged because routing, validation, database reads and
  JSON properties are unchanged; OpenAPI schema type names now use the Dto suffix.

- 2026-11-04: moved runtime behavior from Modeling partials into conventional Domain
  entities with local domain events and read-only collections. The Domain generator was
  subsequently removed: declarations and behavior are now maintained together in each
  entity file; enums are maintained in Domain/Enums. NMF output generation stays separate.
  Public read HTTP/CQRS flow and opt-in Development seeding were subsequently added,
  with SQLite TestServer and PostgreSQL HTTP checks. Category query caching was added
  subsequently as documented above; mutation endpoints/inter-service transport remain absent.
  Replaced NMF EF probes with seven-type Domain mapping checks. A subsequent persistence
  setup adopts those mappings in Infrastructure with a design-time factory, InitialCreate,
  scoped DI and optional database-only Compose. Tests now use the real context and apply/
  roll back migrations on PostgreSQL 16/17. Current diagrams include explicit CLI/database
  paths; HTTP, workers, storage and inter-service integrations remain unimplemented.
- Earlier model-only changes added ChangeSequence and the decision/recovery/award
  structure. These remain structural NMF test interactions, separate from Domain operations.

## Owner-confirmed photo focus

```mermaid
sequenceDiagram
    actor Owner
    participant L as Listings API
    participant M as Matching API and worker
    participant DB as Matching PostgreSQL
    participant AI as Authenticated inference API
    Owner->>L: 1. Read the upright original with JWT
    Owner->>L: 2. Optionally request localization for the owned revision
    L->>M: 3. Authenticate and enqueue proposal
    M->>L: 4. Read upright original through the private photo endpoint
    M->>AI: 5. Run Qwen localization and validate boxes
    M->>DB: 6. Save proposals or retry state
    Owner->>L: 7. Confirm a proposed, adjusted or manual box
    L->>M: 8. Compare current selection and queue the confirmed crop
    M->>L: 9. Read rendered crop of the exact original revision
    M->>AI: 10. Generate DINOv3 embedding
    M->>DB: 11. Commit crop vector and switch active representation if still selected
    Owner->>L: 12. Poll status, then restart suggestions for an owned Lost listing with a fresh cursor
```

Listings checks ownership for drafts and open listings. It preserves the original
photo payload and dismissal history. A failed proposal leaves manual confirmation
available. A superseded job cannot activate a representation.

Merging a category queues its canonical ID for the catalog refresh worker in the same transaction. Subsequent snapshots carry the retained category and the listing’s optional map coordinates.
