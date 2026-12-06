# Listings Infrastructure and migrations

The Open editor loads the owner’s Open listing and category assignments in the transaction. Profile summaries include the revision used to confirm a withdrawal.

This project implements Listings-owned EF Core persistence: [ListingsDbContext](Persistence/ListingsDbContext.cs),
[entity configurations](Persistence/Configurations/), the [design-time factory](Persistence/ListingsDbContextFactory.cs),
[migrations and model snapshot](Persistence/Migrations/) and opt-in DI registration.
EF Core/tooling is pinned to **10.0.12**, Npgsql EF provider to **10.0.3**.
Domain remains independent of EF and NMF. The API now composes Application read queries
with the EF [ListingsReadStore](Persistence/ListingsReadStore.cs).

The MapCoordinates migration adds nullable latitude and longitude columns with a paired bounds constraint. The public radius filter compares spherical distances in SQL before count and pagination. Existing text-only locations retain null coordinates.

The public photo read joins the photo payload to its listing and applies the Open-state filter in the same SQL query. Both the preview and full image use this check.

Public profile queries filter the Open listings by author ID before counting and paging. The owner list filters by author ID before applying optional state, type and closure reason, counting and paging. Its read model uses the existing Listings table. Draft photo reads join the payload to a listing filtered by author and Draft state. Deleting an owned draft uses the existing cascade relationships for its photo, payload and category assignments.

## Database ownership and mapping

The service owns the `listingsservice` PostgreSQL database. InitialCreate creates
Listings, Photos, Categories, ListingCategories, MatchDecisions, Recoveries and
CredibilityEntries. AddListingsOutbox adds OutboxMessages to the same database, alongside
EF migration history. AddPhotoPayloads adds one private bytea payload per uploaded photo, with a cascading foreign key to Photos. Existing metadata needs no backfill.
AddListingMatchingAvailability adds `Listings.MatchingAvailability` (integer, default Available)
and derives it in SQL from existing decisions: listings in an Accepted decision become Reserved and
both listings of a Confirmed decision become Consumed. Its rollback drops the column. Auth user IDs are logical values: no
Users table or cross-service foreign key is created.

`AddSuggestionDismissals` stores owner reviews keyed by the ordered listing pair and their
original photo IDs. It records the source and candidate photo revisions shown at dismissal.
The records stay independent of match decisions and recoveries.

- ListingCategory uses `(ListingId, CategoryId)` as its composite key.
- Photo.ListingId, Recovery.MatchDecisionId and CredibilityEntry.RecoveryId are unique.
- Listing owns Photo/assignments with cascade deletion; shared Categories and historical
  decision/recovery/award relationships use Restrict.
- Listing Revision/ChangeSequence and MatchDecision State are optimistic concurrency tokens.
- OccurredOn maps to PostgreSQL `date`; audit/publication timestamps map to
  `timestamp with time zone` and require UTC values. Traits use PostgreSQL `text[]`.
- Private setters and List backing fields allow materialization and read-only public views.
- Lookup indexes cover author, listing state/type, category name and award beneficiary.
- Aggregate DomainEvents are ignored as EF columns. The shared OutboxDbContext maps them
  through ListingsOutboxEventMapper and saves their rows atomically with business changes;
  events are cleared after commit. DbContext owns mapping, while shared components coordinate
  transactions and event cleanup. Each `ListingChanged` becomes a version-1
  `listings.listing.search-snapshot` row through `ListingSearchSnapshots`.
- `Listing.Photo`, `Listing.Categories` and `ListingCategory.Category` are auto-included, so
  every query that loads a Listing, including through decision Includes, loads the whole
  aggregate and its snapshots carry the real photo and category keys.

The lifecycle store checks accepted reservations and confirmed recoveries. The transaction behavior saves decisions, listing sequences, recoveries, awards and their Outbox messages together. The [worker](../SmartLost.ListingsService.Worker/README.md)
supports read-only inspection and opt-in RabbitMQ delivery with broker acknowledgement. Public reads use AsNoTracking projections to DTOs;
filtering, sorting, count and pagination run in SQL. The read adapter does not save data
or call Auth/Matching/Blob Storage. See [query contracts](../SmartLost.ListingsService.Application/README.md).

## Local database and configuration

From the repository root, create ignored local files without overwriting existing ones:

```sh
cp -n .env.example .env
cp -n src/Services/Listings/SmartLost.ListingsService.Api/appsettings.example.json src/Services/Listings/SmartLost.ListingsService.Api/appsettings.json
cp -n src/Services/Listings/SmartLost.ListingsService.Api/appsettings.Docker.example.json src/Services/Listings/SmartLost.ListingsService.Api/appsettings.Docker.json
```

Match the root `.env` LISTINGS_POSTGRES_PASSWORD with both JSON connection passwords.
Local API/EF uses `Host=localhost;Port=5433`; the container JSON uses `Host=listings-db;Port=5432`.
EF reads settings/environment, not `.env`. Infrastructure links the local appsettings.json
into its design-time output, excluding examples and Docker settings; nothing is published.

[Root Compose](../../../../docker-compose.yml) owns the three-service development stack.
Listings keeps a separate PostgreSQL database/user, health check and named volume.
Its API exposes port 5081 and reads appsettings.Docker.json from a read-only bind mount.
Start only its database before applying migrations:

```sh
docker compose config --quiet
docker compose up -d --wait listings-db
```

Stop only Listings without deleting data:

```sh
docker compose stop listings-service listings-db
```

`docker compose down` removes the entire shared stack's containers/network while retaining
volumes. `docker compose down --volumes` is destructive for managed volumes. An adopted
external Listings volume is preserved: set LISTINGS_POSTGRES_VOLUME to its existing name
and LISTINGS_POSTGRES_VOLUME_EXTERNAL=true in root `.env` before migrating an old stack.
Fresh setups leave those variables unset. The current local setup adopts listings_listings-db-data.
Changing the password setting does not rotate credentials inside an initialized volume.
See [API container setup](../SmartLost.ListingsService.Api/README.md#docker-api-and-database).

## EF CLI

The [local Kubernetes runbook](../../../../deploy/kubernetes/README.md) provides an
alternative explicit migration path: build the API Dockerfile's `migrations` target,
then run `migrations/listings-job.yaml` with the cluster's connection Secret. The bundle
uses this same design-time factory and checked-in migration; it does not require the
SDK/EF CLI inside the runtime pod. Kubernetes data is independent of Compose data.

Run from the repository root. Infrastructure is both the target and startup project;
its design-time factory works without an executable API or a running database for
schema-only commands.

```sh
dotnet tool restore
dotnet restore src/Services/Listings/Listings.slnx --locked-mode
dotnet ef dbcontext info --project src/Services/Listings/SmartLost.ListingsService.Infrastructure --startup-project src/Services/Listings/SmartLost.ListingsService.Infrastructure --context ListingsDbContext
dotnet ef migrations list --no-connect --project src/Services/Listings/SmartLost.ListingsService.Infrastructure --startup-project src/Services/Listings/SmartLost.ListingsService.Infrastructure --context ListingsDbContext
dotnet ef migrations has-pending-model-changes --project src/Services/Listings/SmartLost.ListingsService.Infrastructure --startup-project src/Services/Listings/SmartLost.ListingsService.Infrastructure --context ListingsDbContext
```

Apply the existing migration after starting the database and configuring credentials:

```sh
dotnet ef database update --project src/Services/Listings/SmartLost.ListingsService.Infrastructure --startup-project src/Services/Listings/SmartLost.ListingsService.Infrastructure --context ListingsDbContext
```

For a later model change, update the manual Domain entities and EF configurations,
then create and review a new migration (replace `DescribeYourChange`):

```sh
dotnet ef migrations add DescribeYourChange --project src/Services/Listings/SmartLost.ListingsService.Infrastructure --startup-project src/Services/Listings/SmartLost.ListingsService.Infrastructure --context ListingsDbContext --output-dir Persistence/Migrations
```

Format new migration files with `dotnet format Aset.slnx`, build and run the tests below.
The repository analyzers also apply to migrations; use collection expressions for
constant array arguments if CA1861 flags generated code. No migration runs automatically
from DI registration, API startup or Compose startup.

Generate an idempotent PostgreSQL SQL script offline:

```sh
dotnet ef migrations script --idempotent --project src/Services/Listings/SmartLost.ListingsService.Infrastructure --startup-project src/Services/Listings/SmartLost.ListingsService.Infrastructure --context ListingsDbContext
```

## Configuration precedence and CI readiness

The factory loads its output-directory appsettings.json by default. Pass
`-- --SettingsFile /absolute/path/appsettings.json` to an EF command for an explicit file;
a missing explicitly requested file fails. It also loads appsettings.{environment}.json,
where DOTNET_ENVIRONMENT takes precedence over ASPNETCORE_ENVIRONMENT and the default
is Development. Environment variables override JSON; arguments after `--` override both.

Use **`ConnectionStrings__ListingsDatabase`** for CI/local environment-based credentials.
A future approved migration job can receive it from GitHub Secrets without writing a
settings file or putting credentials in command arguments. No cloud migration/deployment
job is activated in this change. Schema-only operations have a password-free fallback
`Host=localhost;Port=5433;Database=listingsservice;Username=listingsservice`; it supplies
provider metadata and does not provision or connect to a database.

Future application hosts can call `services.AddListingsPersistence(configuration)`;
it requires a nonblank ListingsDatabase connection and registers a scoped context.
The API invokes it when composing the three public read endpoints. It also registers
IListingsReadStore, the opt-in development seeder and the shared IQueryCache; registration itself does not connect
to the database or Redis, or execute seeding.

`AddListingsOutboxInspection(configuration)` registers the same service-owned database,
event mapper and shared unit of work, then opts into the shared read-only reader/host.
It does not register the API read store, seeder, cache, publisher or delivery processor.
The worker polls oldest pending metadata without modifying delivery state. Apply
AddListingsOutbox before starting it; see the [worker runbook](../SmartLost.ListingsService.Worker/README.md).

After explicitly applying migrations, [seed.sh](../seed.sh) invokes the API's
Development-only `SeedData:Only` mode to run the same transactional seeder and exit
without starting HTTP. It uses the existing local connection configuration and preserves
fixtures on sequential reruns. See [seed commands and data](../SmartLost.ListingsService.Api/README.md#optional-development-fixtures).

## Verification

- [Unit tests](../../../../tests/Listings/SmartLost.ListingsService.UnitTests/README.md):
  real mapping on isolated SQLite, offline Npgsql migration/script checks, snapshot drift,
  configuration precedence and scoped DI without opening a database connection.
- [Integration tests](../../../../tests/Listings/SmartLost.ListingsService.IntegrationTests/README.md):
  checked-in migration apply, domain graph writes, concurrency, restrictive deletion,
  rollback and reapply on disposable PostgreSQL 16 and 17. Docker required.
- [Communication diagram](../COMMUNICATION.md) and [verification report](../../../../docs/LISTINGS_EF_COMPATIBILITY.md).

## Query cache backend

Listings calls `AddBuildingBlocksQueryCache(configuration, "listings")`. With
`ConnectionStrings:Redis` the shared `DistributedQueryCache` stores entries in Redis;
otherwise it uses a process-local store. Only the Application category query is
annotated; no new table or schema migration is required. See [cache policy and limitations](../../../../docs/QUERY_CACHING.md).

### Continuous delivery composition

`AddListingsOutboxDelivery(configuration)` registers ListingsDbContext, the shared leased
processor and continuous delivery host, binding `Outbox` and `OutboxDelivery`. The Worker
adds the separate shared RabbitMQ transport in Publish mode. Infrastructure owns no broker
connection or Matching consumer. Inspect mode retains its independent no-write reader.

DraftAnalysisStore queues one Outbox message per operation and revision using a deterministic key and INSERT ON CONFLICT. MatchingAnalysisReader reads the authenticated Matching status endpoint using the shared service credential.

ListingLifecycleStore loads owned drafts, tracks both roots of a match, and applies owner-scoped reads for outgoing and incoming decisions. Listing sequence concurrency prevents competing approvals from reserving the same report. ListingsUnitOfWork maps conflicting saves to HTTP-facing conflict results. The schema stores these changes, recoveries, awards and Outbox rows.

`MatchChatMessages` stores private handover messages under their match decision. The decision and message
ID index supports keyset reads. Writes lock the decision row in the PostgreSQL transaction, which serializes
a send with recovery and invalidation. An index makes client message IDs unique per decision and sender.

## Category review

Listings owns the reusable category catalog. Publication creates or reuses the confirmed normalized name under a unique index. Changes to the catalog and its cache version commit together. To review active categories and their assignment counts, run this query in pgAdmin against the Listings database.

```sql
SELECT c."Id", c."NormalizedName", c."BroadClass", count(lc."ListingId") AS assignments
FROM "Categories" c
LEFT JOIN "ListingCategories" lc ON lc."CategoryId" = c."Id"
WHERE c."MergedIntoId" IS NULL
GROUP BY c."Id"
ORDER BY c."NormalizedName";
```

To merge two synonyms, connect as the procedure owner or an authorized database operator. Substitute the UUID of the duplicate first and the UUID of the category to keep second.

```sql
CALL merge_listing_category('<duplicate-id>'::uuid, '<category-to-keep-id>'::uuid);
```

The procedure moves assignments, coalesces duplicates and retains the old name as an alias for future publications. The old ID still resolves when selecting a category by ID or filtering listings. The public catalog shows the retained category. The merge also enqueues the retained category for the snapshot refresh worker so Matching receives the new names for affected open reports.

`AddListingsSnapshotBackfill(configuration)` registers the finite Backfill worker mode:
`ListingSnapshotBackfill` stages the current snapshot of every published listing with
deterministic message IDs and `ON CONFLICT DO NOTHING`, and `ListingSnapshotBackfillService`
runs it once, then stops the host. See the [worker runbook](../SmartLost.ListingsService.Worker/README.md#snapshot-backfill).
