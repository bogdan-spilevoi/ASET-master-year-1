# Listings Outbox worker

Standalone .NET 10 host with explicit `Worker:Mode`: **Inspect** (default), **Publish** or the
finite **Backfill**. Kubernetes runs Publish continuously. Root Compose does not start this
worker or RabbitMQ. There is no HTTP listener or migration on startup.
See [communication diagrams](../COMMUNICATION.md).

## Modes

| Mode | Behavior |
| --- | --- |
| Inspect | Shared no-tracking reader samples the oldest 20 pending rows every 10 seconds; logs metadata only. Never claims, acknowledges or changes attempts. Deferred/leased rows may appear repeatedly. |
| Publish | The shared host opens a fresh scope immediately after a full confirmed batch and waits two seconds after idle or failure. The processor sends up to 20 messages through the shared RabbitMQ publisher. |
| Backfill | Stages the current search snapshot of every published listing in the Outbox, logs the counts and exits; exit code 1 on failure. Publish delivers the rows. |

Publish connects lazily and declares durable topic exchange `smartlost.events` and the
configured durable classic queues: `smartlost.listings.notifications` (binding `listings.*`)
and, in Kubernetes and the example settings, `smartlost.matching.listing-snapshots`
(binding `listings.listing.search-snapshot`). Messages are
persistent, mandatory and awaited with publisher confirms. `ProcessedOn` records broker
acceptance, **not consumer processing**. The queue can accumulate messages without a
consumer. Messages are not automatically deleted from the Outbox after delivery.

Failures release the claim and schedule exponential retries (2 seconds, capped at 5
minutes); default maximum is 8 attempts, then the row is dead-lettered **in PostgreSQL**.
There is no automatic dead-letter replay, broker DLQ or alerting component. Inspect the
row/error and correct the cause before a controlled manual replay. Expired leases can be
reclaimed; host cancellation can leave an in-flight lease until its 2-minute expiry.
A duplicate is possible after broker acknowledgement but before the DB update, and
ordering is not guaranteed. Matching's snapshot consumer applies only a strictly newer
`ChangeSequence`, which makes duplicates and late snapshots no-ops.

No broker availability check occurs when there are no due messages. A Running worker
means the process is alive; review logs and Outbox state to assess actual delivery.
`OutboxDelivery:PollInterval` accepts 1 second–1 hour. See the
[transport configuration](../../../BuildingBlocks/SmartLost.BuildingBlocks.Messaging.RabbitMq/README.md).

## Database and message contracts

Apply the Listings migrations, including `AddListingMatchingAvailability`, through the
[migration commands](../SmartLost.ListingsService.Infrastructure/README.md#ef-cli).
Business changes and their messages share the Listings transaction. Current version-1 payloads:

| Type | Payload |
| --- | --- |
| `listings.listing.search-snapshot` | [`ListingSearchSnapshot`](../../../Contracts/SmartLost.Contracts.Listings/ListingSearchSnapshot.cs): listing, owner, type, occurrence date, source revision, change sequence, current photo ID/revision, search eligibility, category keys, colour, traits and location. One per change sequence of every affected published listing. |
| `listings.match-decision-changed` | Decision ID, state and optional recovery ID. |

Envelopes preserve event ID/time. The former `listings.listing-changed` metadata
notification is no longer written; rows already in an Outbox still publish to the
notifications queue. Drafts produce no snapshot. Migrations and unchanged seed reruns do not
invent historical messages; use Backfill for listings published before this contract.

## Snapshot backfill

Backfill keyset-pages listings with `ChangeSequence > 0` by listing ID, up to
`SnapshotBackfill:BatchSize` (default 100, 1–1000). Each batch reads the rows, photos and
categories in one database statement and stages the mapped snapshots in one parameterized
insert. Message IDs come from the listing ID and the sequence read. With
`ON CONFLICT DO NOTHING`, a rerun stages rows only for listings that changed since. A lifecycle change that commits during the backfill gets its own newer snapshot, so the
older backfill snapshot cannot overwrite it in Matching.

```sh
dotnet run --project src/Services/Listings/SmartLost.ListingsService.Worker -- --SettingsFile "$PWD/src/Services/Listings/SmartLost.ListingsService.Worker/outboxsettings.json" --Worker:Mode Backfill
kubectl --context kind-smartlost-local -n smartlost exec deployment/listings-outbox-worker -- dotnet SmartLost.ListingsService.Worker.dll --Worker:Mode Backfill
```

The second command runs a one-off process inside the running Publish worker container, which
already has the database settings; the Publish process there delivers the staged rows.

## Local host

Create the ignored settings file, edit database credentials, and leave Inspect for
read-only use. The example database uses Compose host port 5433:

```sh
cp -n src/Services/Listings/SmartLost.ListingsService.Worker/outboxsettings.example.json src/Services/Listings/SmartLost.ListingsService.Worker/outboxsettings.json
dotnet run --project src/Services/Listings/SmartLost.ListingsService.Worker -- --SettingsFile "$PWD/src/Services/Listings/SmartLost.ListingsService.Worker/outboxsettings.json"
```

Publish requires real RabbitMq connection/credential/binding settings and
`--Worker:Mode Publish`. The cluster broker has no host AMQP mapping; running the worker
inside Kubernetes is the documented publishing setup. Environment variables override JSON,
command-line settings override both. Settings are excluded from Git/image/publish output.

## Containers and Kubernetes

```sh
docker build --provenance=false --file src/Services/Listings/SmartLost.ListingsService.Worker/Dockerfile --tag smartlost-listings-worker:local .
kubectl --context kind-smartlost-local -n smartlost logs deployment/listings-outbox-worker --tail=50
```

The non-root worker Deployment has one replica, no Service/port, ConfigMap JSON and
Secret-backed database/Rabbit credentials. The [Kubernetes runbook](../../../../deploy/kubernetes/README.md)
covers the broker StatefulSet/PVC, patched broker image, migration ordering and startup.
Existing CI builds/scans the worker image; configured CI is distinct from a successful run.


In Publish mode the catalog refresh worker also drains committed category-name and
broad-class changes. It reads assigned open listings by stable category ID and atomically
stages their snapshots with the resume position. Neither the worker nor Matching regenerates
a compatible photo vector for a catalog metadata change.
