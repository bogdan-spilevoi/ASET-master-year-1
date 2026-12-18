# Listings service

Listings owns the lost/found domain model, confirmed categories, photo metadata,
match decisions, recoveries and the credibility ledger. Credibility is a module within
Listings for the semester MVP.

The publication monitor checks revision use after the transaction completes and
exports verdicts to the opt-in [local monitoring stack](../../../deploy/kubernetes/monitoring/README.md).
A stale commit records error event 2230 with the listing ID and both revisions.

Public report details include the stored author ID. The web client resolves the current username and email confirmation status through Auth. The public profile reads `GET /api/listings?authorId={id}` for that author’s Open reports. The filter applies before counting and pagination.

## Report locations

Draft PATCH accepts numeric WGS84 `latitude` and `longitude` together. Omitting both preserves the pin. Drafts can be saved without a pin. Public API publication requires a pin and accepts an empty landmark (`location`). Existing published text-only reports remain readable. For example, `GET /api/listings?latitude=44.435&longitude=26.05&radiusMeters=500` returns nearby open reports. Supply all three parameters with a radius of 1–50000 metres. Reports without coordinates appear in the unfiltered board and are omitted from radius searches.

## Current state

The authenticated owner list includes drafts, open and closed reports. The [API guide](SmartLost.ListingsService.Api/README.md#my-listings) describes its filters.

Browser requests use the access cookie set by Auth, along with same-origin browser headers and
the expected account ID. Listings validates the JWT and checks the signed account. Swagger and
API clients can authenticate with a bearer JWT. [Browser session contract](../../../docs/AUTHSERVICE.md#browser-sessions)

The [Domain model](SmartLost.ListingsService.Domain/README.md) has conventional .NET
entities with shared aggregate/entity bases, guarded partial methods, private setters,
protected collections and local domain events. Each entity is maintained manually in
Domain/Entities with its properties, constructor and behavior in the same file. The separate [NMF Modeling library](SmartLost.ListingsService.Modeling/README.md)
retains generated ModelElements, metamodel metadata and XMI samples.

[Infrastructure](SmartLost.ListingsService.Infrastructure/README.md) now implements
ListingsDbContext, entity configurations, a design-time factory, scoped DI registration
and the InitialCreate, AddListingsOutbox, AddPhotoPayloads, AddListingMatchingAvailability
AddSuggestionDismissals, PublishedCategoryMetadata and catalog refresh migrations through RefreshMergedCategories. [Root Compose](../../../docker-compose.yml) manages
its local PostgreSQL container alongside the Auth and Matching databases. The executable [API](SmartLost.ListingsService.Api/README.md)
now exposes public category/listing/detail reads through [Application CQRS](SmartLost.ListingsService.Application/README.md).
Its [Dockerfile](SmartLost.ListingsService.Api/Dockerfile) and the root Compose file
run the API beside its own database, retaining a separate data volume.
The API and worker pin the refreshed ASP.NET `10.0.16` runtime digest with patched
Ubuntu `login` and `passwd` packages. [USN-9867-1](https://ubuntu.com/security/notices/USN-9867-1)
A standalone [worker](SmartLost.ListingsService.Worker/README.md) supports read-only Inspect,
RabbitMQ Publish and a finite snapshot Backfill mode. Local Kubernetes enables confirmed, persistent publishing to
a durable queue. Authenticated users can [upload a draft with a photo](SmartLost.ListingsService.Api/README.md#upload-a-draft-from-swagger). Owners can request Qwen traits and DINO embeddings separately and poll the analysis from Listings Swagger. Owners can reopen, edit, delete and publish drafts, then record manual decisions, recovery or withdrawal. See the [Swagger walkthrough](SmartLost.ListingsService.Api/README.md#publish-and-recover-from-swagger).
Runtime layers do not reference Modeling or NMF.

The public board requests a JPEG preview for visible report cards. The detail page requests a JPEG or PNG at full resolution. Both reads check that the listing is Open and re-encode the stored pixels upright without copying uploaded metadata such as EXIF/GPS. Listings retains the original for the private draft editor and internal analysis.

The API registers shared profiling, authorization and caching behaviors. Catalog and Open listing reads are public. Private drafts require the owner. Only GetCategoriesQuery is cacheable. Profiling observes every MediatR
request, while listing/detail reads still query current data.

Main owns the application's lifetime and delegates construction/startup to separate methods.
Seed-only startup is tested directly without asking WebApplicationFactory to start a host
that intentionally exits; the Production rejection and no-HTTP behavior remain enforced.

The [numbered communication diagrams](COMMUNICATION.md) distinguish current generation,
Domain/test interactions from proposed integrations. Update them with affected service
code/configuration/test changes; CI checks document changes and reviewers check accuracy.

## Projects and dependency direction

| Project | Responsibility | References |
| --- | --- | --- |
| [Api](SmartLost.ListingsService.Api/README.md) | Draft, publication, withdrawal and manual recovery endpoints, internal photo reads, public GET controllers, validation/result HTTP adapters, OpenAPI and composition. | Application, Infrastructure, BuildingBlocks.AspNetCore. |
| [Application](SmartLost.ListingsService.Application/README.md) | Owner-authorized commands, private and public queries, persistence ports and DTOs. | Domain, BuildingBlocks.Application. |
| [Domain](SmartLost.ListingsService.Domain/README.md) | Manual entity declarations and business behavior. | BuildingBlocks.Core, Contracts.Listings. |
| [Infrastructure](SmartLost.ListingsService.Infrastructure/README.md) | Service-owned EF persistence, migration tooling and worker registration; blob adapters pending. | Application, Domain, BuildingBlocks.Infrastructure. |
| [Modeling](SmartLost.ListingsService.Modeling/README.md) | Ecore/NMeta/XMI representation, independent of runtime entity maintenance. | NMF-Basics; no runtime project references. |
| [Worker](SmartLost.ListingsService.Worker/README.md) | Inspect/Publish Outbox host and finite snapshot Backfill; broker-confirmed delivery in Kubernetes, no HTTP listener. | Infrastructure, shared RabbitMQ transport.  |

[Listings.slnx](Listings.slnx) and root [Aset.slnx](../../../Aset.slnx) list the same
project files, alongside shared dependencies and Listings tests; solutions do not
reference solutions. No Listings implementation references another microservice.
The shared [Listings contract](../../Contracts/SmartLost.Contracts.Listings/README.md)
supplies `ListingType`; runtime DTOs, queries and entities use the same enum. Its numeric
values and existing JSON representation are unchanged; no database migration is required.

## Ownership and remaining integration

Only Listings accesses its database; private photo payloads live in its PostgreSQL database. Auth user IDs and Matching
identifiers are logical references, without cross-service physical foreign keys.
Listings checks ownership, reviewed revisions, active reservations and consumed Found eligibility.
Owners can edit or withdraw Open reports from their profile. A changed revision or withdrawal invalidates unconfirmed decisions. The unit of work saves domain changes and their
Outbox messages together. Every change sequence of a published listing stages a version-1
search snapshot for Matching's projection, including reservation, release, withdrawal and
recovery of each affected listing; drafts stage none. Matching also receives explicit draft
analysis requests. The suggestions feed lets Lost owners review Found candidates. It uses Matching
for rank and Listings for visibility, current revisions and review history. Apply `AddSuggestionDismissals` before using
the feed. [Listings API contract](SmartLost.ListingsService.Api/README.md#suggestions-and-not-my-item)

## Azure staging

The [Azure runbook](../../../deploy/azure/README.md) deploys Listings behind the
public frontend, with a separate internal listener for Matching photo reads and
a worker for RabbitMQ outbox delivery.

## Development

From the repository root, using the pinned SDK:

```sh
dotnet restore src/Services/Listings/Listings.slnx --locked-mode
dotnet build src/Services/Listings/Listings.slnx --no-restore --configuration Release --warnaserror
dotnet test tests/Listings/SmartLost.ListingsService.UnitTests/SmartLost.ListingsService.UnitTests.csproj --no-build --no-restore --configuration Release
```

Run the [API on localhost:5081](SmartLost.ListingsService.Api/README.md#local-setup); optional
Development-only fixtures can be inserted separately with `sh src/Services/Listings/seed.sh`
from the repository root, or during startup with `--SeedData:Enabled=true`.
The standalone script exits after seeding; the API's HTTP launch profile requests opening
Swagger at `/swagger`. Startup never migrates
the database. Edit runtime entities directly in Domain;
[NMF regeneration](SmartLost.ListingsService.Modeling/README.md#regeneration) applies only to Modeling.
The [unit suite](../../../tests/Listings/SmartLost.ListingsService.UnitTests/README.md)
checks model/XMI behavior, Domain invariants, the real Infrastructure mapping and
HTTP/CQRS flows on isolated SQLite/offline Npgsql. It needs no Docker. The new
[integration suite](../../../tests/Listings/SmartLost.ListingsService.IntegrationTests/README.md)
applies the checked-in migration, verifies persistence and rolls back/reapplies on disposable
PostgreSQL 16 and 17; an additional PostgreSQL 16 case exercises real HTTP read flows. Docker is required only for integration tests.
See [local database and exact EF commands](SmartLost.ListingsService.Infrastructure/README.md)
and the [verification report](../../../docs/LISTINGS_EF_COMPATIBILITY.md).
Migration application is explicit; no API/Compose startup or DI registration migrates a database.

For the containerized API after migration, run from the repository root:

```sh
docker compose up -d --build listings-service
```

The API reads the ignored `SmartLost.ListingsService.Api/appsettings.Docker.json`,
mounted read-only as `/app/appsettings.json`, like Auth and Matching. Create it from
`appsettings.Docker.example.json` and match its password to the root `.env` value.
All three APIs and their databases now share one Compose project; databases stay separate.

An alternative [local Kubernetes setup](../../../deploy/kubernetes/README.md) runs the Listings module with three API replicas, a separate PostgreSQL/PVC and an explicit migration-bundle
Job. It keeps Compose data separate. The existing API Dockerfile has an opt-in
`migrations` target; the default target remains the API. A one-replica Publish worker
has its own Dockerfile/Deployment and no network port. RabbitMQ runs as a separate
StatefulSet with a retained PVC and internal Service.
Use [the local helper](../../../k8s.sh): `./k8s.sh deploy listings` rebuilds/loads API,
worker and migration images, runs the migration Job, then updates both Deployments.
`./k8s.sh migrate listings` applies the latest rebuilt bundle alone; `migration-add <Name>`
generates a new local migration. See the [command guide](../../../deploy/kubernetes/README.md#short-local-commands).
`deploy listings` starts the shared internal Redis query cache. All three API replicas share cached
categories. A Redis readiness timeout warns and allows deployment to continue.
The local overlay exposes Listings at `http://localhost:5082` through NodePort
30081 and a loopback Kind host mapping; no port-forward process is required.

For Compose, Swagger remains at `http://localhost:5081/swagger`; the container connects to
`listings-db:5432`, while local tools still connect through `localhost:5433`.
See [container setup, seed and lifecycle commands](SmartLost.ListingsService.Api/README.md#docker-api-and-database).

## Design references

- [Team 2 publication BPMN](../../../docs/bpmn/team2-publication/README.md)
- [MDD iterations and evidence](../../../docs/MDD_ITERATIONS.md)
- [BuildingBlocks](../../../docs/BUILDING_BLOCKS.md)
- [Application architecture](../../../docs/SMARTLOST.md)
- [Listings component diagrams](../../../docs/diagrams/member-4/README.md)
- [Azure and local AI plan](../../../docs/AZURE_STUDENT_ARCHITECTURE.md)

## Reusable categories

A draft stores the owner’s proposed item type and optional broader class. Publication resolves the normalized name in the Listings catalog and attaches its ID in the same transaction as the listing. A new category is immediately selectable on subsequent catalog reads. Operators can periodically [review and merge synonyms](SmartLost.ListingsService.Infrastructure/README.md#category-review).

## Category query caching

GetCategoriesQuery uses the shared attribute-driven MediatR cache with a 300-second
absolute TTL. Compose and Kind store it in the internal Redis (`ConnectionStrings__Redis`),
shared by all replicas under keys `smartlost:listings:<environment>:...`. Without that
setting, for example in unit tests or a plain `dotnet run`, a process-local store is used.
Only successful results are cached, and a Redis outage falls back to the database read.
List/detail reads still execute their
Open-only SQL queries. See [flow, policy and AOP explanation](../../../docs/QUERY_CACHING.md).

Owners can request Qwen localization and confirm manual or proposed crops on draft
and open listings. Public display uses the full, uncropped photo, and personal dismissals
keep their original-photo scope. [Focus API and Swagger steps](SmartLost.ListingsService.Api/README.md#focus-on-my-item)

My listings reads the authenticated owner’s listings at `GET /api/listings/mine`.
From their own Lost report, an owner requests a match with a suggested Found report.
The finder approves or rejects on their Found report. Approval reserves both reports,
and the Lost owner confirms recovery after handover. An approved match opens a private handover chat for both owners. Recovery, cancellation and invalidation close the chat. [Match approval API](SmartLost.ListingsService.Api/README.md#publish-and-recover-from-swagger) · [Handover chat API](SmartLost.ListingsService.Api/README.md#handover-chat)

The Lost owner suggestions feed defaults to three internal ten-candidate batches per request and returns up to
three results. Listings accepts Found incident dates up to 30 days before the Lost incident date, inclusive, for the feed, thumbnails and dismissals. An empty page can carry a continuation. The feed GET uses a named per-owner Redis-backed policy when Redis is configured. Matching shortlists across categories using TF-IDF over saved catalog categories and traits, then reranks each batch visually. Overfetched results remain reachable through the public cursor. The API
rechecks thumbnail access on every request and caches rendered bytes per replica by
original photo ID, photo revision and rendering version. See [local performance validation](../../../docs/MATCHING_PERFORMANCE.md).

The suggestion updates endpoint reads a version from Matching after checking that the
source is an owned, eligible Lost listing. Its separate request budget lets the client check for new
suggestions while the current ranking page stays visible. See the [API contract](SmartLost.ListingsService.Api/README.md#suggestions-and-not-my-item).

Listings forwards Matching’s ranking cursors unchanged for owner suggestions. When Matching’s
trait bonus, source category, or active crop changes, a 409 tells the client to restart with no cursor.


Category renames and broad-class edits enqueue refresh work by category ID. The Outbox Publish
worker stages new snapshots in bounded batches without changing listing/photo revisions.
Apply migrations through `RefreshMergedCategories` before starting the updated worker.
