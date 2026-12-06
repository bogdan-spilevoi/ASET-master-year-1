# Listings tests

Runtime tests use `SmartLost.Contracts.Listings.ListingType`. Model tests compare the
generated NMF enum names/values against this contract; Domain structure tests verify
that Listing's type resolves to the contract assembly rather than a local duplicate.

This suite has three independent responsibilities:

- `ListingsModelTests*.cs`: NMF structure, metadata, defaults, opposites, containment,
  notifications, generated expressions and publication/recovery XMI round trips.
- `ListingsBehaviorTests*.cs` and `DomainStructureTests.cs`: conventional Domain
  factories/guards, revisions/sequences, lifecycle, decisions, recovery/award construction,
  local events, encapsulation and consistency of manually maintained Domain fields/enums/defaults
  with the Ecore model. Reflection is used only
  in tests to simulate corrupted materialized state and exercise defensive guards.
- [EfCompatibility](EfCompatibility/): seven Domain entities plus Outbox in the real Infrastructure context and
  relational checks for round trips, private setters, collection backing fields,
  bidirectional navigations, photo replacement/removal, category assignment removal,
  historical FK/unique links, cascades and stale-writer rejection. SQLite is a relational
  database in memory, not EF's InMemory provider. Npgsql generates schema SQL offline.
  `ListingsPersistenceTests` additionally checks migration/snapshot drift, unique/composite
  keys, SQL/rollback generation, design-time settings and scoped DI without connecting.

The handover chat HTTP tests cover both owners, guest and stranger restrictions, pagination,
idempotent sends and closure on recovery or cancellation.

The suite requires no Docker or external database. ListingsQueryFlowTests runs the real
API in TestServer against isolated SQLite: filters/paging, DTOs, Open-only visibility,
400/404, development seed idempotency, Development-only Swagger and production seed suppression.
ListingsSeedStartupTests calls the same startup routine used by Main while owning the
WebApplication lifetime directly. It checks Development seed counts, the exact Production
rejection, and that ApplicationStarted never fires in either seed-only case. A separate
test calls Main directly in Production to verify that disposal preserves the rejection.
Seed-only is deliberately not launched through WebApplicationFactory: that factory
requires a started host and can race the intentional exit/disposal of this CLI mode.
The HTTP factory always sets SeedData:Only=false; ordinary HTTP tests still exercise Main.
Swagger checks include document title, UI document URL and Production unavailability.
`DraftUploadTests` verifies that public photo reads re-encode previously stored photos,
remove uploaded EXIF/GPS and PNG text metadata, apply orientation, and preserve PNG
transparency at full resolution. It also checks preview sizing and unreadable payloads.
Browser writes require the session marker, a same-origin request and a cookie matching the
expected account ID.
`ListingSuggestionsTests` covers the Lost owner restriction on every suggestion route,
the 30-day incident date boundary for the feed, thumbnails and dismissals, the independent
rate limit for version checks, and rechecking the listing after a
concurrent edit or withdrawal.
`ListingSearchSnapshotTests` cover the snapshot raised for publication and Open edits (none for
drafts), reservation, release, withdrawal with counterpart release, a reservation held elsewhere,
recovery, the acceptance guard, incomplete category loading, one save staging a snapshot for every
affected listing after AutoInclude loading, the SQLite backfill (drafts skipped, idempotent rerun,
newer sequence after a change), stable backfill IDs and the Backfill worker mode, including its
failure exit code.
Outbox tests cover snapshot mapping, implicit save atomicity, managed commit/rollback,
read-only worker host configuration and reversible AddListingsOutbox mapping. BuildingBlocks
tests cover bounded no-tracking reads, unchanged delivery state, polling failures,
cancellation and scope disposal. It does not deliver Outbox events or award points to real users. The
[separate integration suite](../SmartLost.ListingsService.IntegrationTests/README.md)
applies actual migrations on disposable PostgreSQL 16 and 17.
See [Domain](../../../src/Services/Listings/SmartLost.ListingsService.Domain/README.md),
[modeling](../../../src/Services/Listings/SmartLost.ListingsService.Modeling/README.md)
and the [EF verification report](../../../docs/LISTINGS_EF_COMPATIBILITY.md).

From the repository root:

```sh
dotnet restore src/Services/Listings/Listings.slnx --locked-mode
dotnet build src/Services/Listings/Listings.slnx --no-restore --configuration Release --warnaserror
dotnet test tests/Listings/SmartLost.ListingsService.UnitTests/SmartLost.ListingsService.UnitTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/unit/SmartLost.ListingsService.UnitTests --collect:"XPlat Code Coverage" --settings coverage.runsettings
```

CI inventories this project and includes executable Domain, Infrastructure and Modeling code in the
unchanged strictly-above-80% overall/changed-code Coverlet gates. The Ecore source is copied into test output for structural consistency checks.
Domain declarations are maintained manually; no Python or Domain generation step is required.

CategoryCachingTests counts category SELECTs through the real HTTP/MediatR/EF flow, verifies
one read for repeated requests, absolute TTL refresh using an injected clock and immutable
cached DTOs. It uses an isolated SQLite connection, the serialized process-local cache
store (no Redis server) and no real-time sleep.

Worker mode tests verify Publish registers the shared processor/continuous host and RabbitMQ
publisher without the inspection reader, and rejects unknown modes. BuildingBlocks tests
cover mandatory persistent properties, waiting for confirms, connection reuse/recovery,
serialized concurrent calls, configuration, continuous polling and scoped cancellation.

ListingLifecycleTests exercises private partial edits, category validation, publication without AI, manual reservations, cancellation, withdrawal and retrying recovery through HTTP and relational SQLite.
