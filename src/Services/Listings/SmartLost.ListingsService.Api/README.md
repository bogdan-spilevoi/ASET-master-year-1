# Listings API

The executable .NET 10 API exposes three public read endpoints. It composes Application
queries, the existing MediatR exception/validation pipeline and Infrastructure EF reads.
Only GET /api/categories uses server-side query caching (300-second absolute TTL);
listing list/details remain uncached. Draft uploads require an Auth access token. Public listing reads
always filter to Open; callers cannot request Draft/Closed data through these endpoints.

## My listings

`GET /api/listings/mine` requires a bearer token. It returns a zero-based page for the authenticated author. Each item includes its ID, title, location, optional occurrence date, type, state, current revision and optional closure reason. Filters can be combined.

| UI filter | Query string |
| --- | --- |
| All | Omit filters |
| Draft | `?state=Draft` |
| Open | `?state=Open` |
| Found | `?type=Found` |
| Closed | `?state=Closed` |
| Recovered | `?closureReason=Recovered` |

Found includes the author's found-item reports in any state. Closed includes both recovered and withdrawn reports. For example, `?type=Found&state=Open&pageIndex=0&pageSize=12` returns the first page of the author's open found-item reports. Missing authentication returns 401 and invalid filters or pagination return 400.

## Upload a draft from Swagger

1. Deploy Listings and Matching to local Kind with `./k8s.sh deploy listings` and `./k8s.sh deploy matching`. Log in to Auth and copy the access token.
2. Open [Listings Swagger](http://localhost:5082/swagger), choose **Authorize**, and paste the raw token. Open **POST /api/listings/drafts** and choose **Try it out**.
3. Choose `Lost` or `Found` and select a JPEG or PNG (up to 10 MiB and 16 megapixels). Execute. The server decodes the file and takes the author ID from the verified JWT subject.
4. A successful upload returns 201 with `listingId`, `revision`, `photoId` and `photoRevision`. The draft and original image bytes are saved in the same database transaction. Drafts stay hidden from public reads.

Matching can retrieve the original bytes from `GET /internal/listings/{listingId}/photos/{photoId}/revisions/{revision}` through ClusterIP `http://listings-photos`. Only the private listener on container port 8082 serves this route. It requires the dedicated `X-Listings-Photo-Key` header. An unknown reference returns 404. Seeded metadata has no uploaded bytes. Uploading a draft does not start inference.

Kind reuses the Auth JWT signing key and provisions the shared photo-reader Secret with `k8s.sh`. For Compose, set `Jwt:SigningKey` in the ignored Listings Docker settings to the Auth value, match `Jwt:Issuer` and `Jwt:Audience` if customized, and set a random `LISTINGS_PHOTO_API_KEY` in the ignored root `.env`. For direct host runs set `ListingsPhotos__ApiKey` for both processes and `Jwt__SigningKey` for Listings. The default local photo-client origin is `http://localhost:8082`.

From Profile or Swagger, the owner can fetch the original image using `GET /api/listings/drafts/{id}/photo` and discard the draft with `DELETE /api/listings/drafts/{id}` (204). Both require the owner's JWT. Unknown IDs, other owners' drafts and published listings return 404. A photo without an uploaded payload also returns 404.

## Analyze the uploaded draft

Keep the Auth token in Swagger and use the `listingId` from the upload. These operations take no request body.

| Operation | Result |
| --- | --- |
| `POST /api/listings/drafts/{listingId}/traits` | Queues Qwen trait extraction. |
| `POST /api/listings/drafts/{listingId}/embedding` | Queues DINO embedding independently. |
| `GET /api/listings/drafts/{listingId}/analysis` | Returns the current photo reference, separate `traits` and `embedding` states, and Qwen `suggestions` when ready. The embedding result includes its model and dimensions. |

Each POST returns 202 with a Location pointing to the GET. Poll GET until the requested state becomes `Ready` or `Failed`. A missing draft, missing upload or another owner's draft returns 404. Successful results survive pod restarts. Duplicate requests reuse the same job, including its terminal outcome. Save the traits selected by the owner through PATCH on the draft.

Kind enables the pipeline and sets broker credentials, routing and internal service URLs. Start the AI laptop and HTTPS tunnel, then deploy Matching and Listings. Default standalone and Compose settings disable the enqueue endpoints (503). Enabling them requires a running Listings Outbox publisher bound to `smartlost.matching.draft-analysis`, Matching with `DraftAnalysis:WorkerEnabled=true` and the private photo service credential.

## Publish and recover from Swagger

1. Use the owner's bearer token. Read `GET /api/listings/drafts/{id}` for private content, photo metadata and the current revision.
2. Choose an existing or new category name. Send `PATCH /api/listings/drafts/{id}` with the current revision. You can save partial drafts before AI finishes. For example:

   ```json
   {
     "expectedRevision": 2,
     "title": "Blue backpack",
     "description": "Canvas backpack with a front pocket",
     "location": "Campus library",
     "latitude": 44.435,
     "longitude": 26.05,
     "occurredOn": "2026-01-15",
     "colour": "blue",
     "traits": ["front pocket"],
     "categoryName": "backpack",
     "broadClass": "bags"
   }
   ```

   The draft keeps the proposed name private until publication. Existing clients can send `categoryIds` from `GET /api/categories` instead of a name and broad class. Omitting both category inputs preserves the choice. Supply `[]` to clear a collection or an empty string to clear colour. Each successful patch returns the saved draft and its new revision. A stale revision returns 409.
3. Send `POST /api/listings/drafts/{id}/publish` with `{"expectedRevision": 3}`, substituting the latest revision. Publication requires title, description, a map pin, a valid occurrence date and a reviewed category. A previously unseen name is created on successful publication. A 204 makes the listing available on the public detail route. The AI host may be offline.
4. For a manual match, publish an opposite-type listing using a second account. Read both public details for the current revisions. As the Lost owner, send `POST /api/listings/{lostId}/match-decisions` with `foundListingId`, `lostRevision`, `foundRevision` and `choice` ("Accept" or "Reject"). The response includes `decisionId`. A reservation conflict or stale revision returns 409. A rejected decision applies to that reviewed pair.
5. With the same token, send `POST /api/match-decisions/{decisionId}/cancel-acceptance` to release a reservation, or `POST /api/match-decisions/{decisionId}/confirm-recovery` after the physical return. These operations take no body. Confirmation returns a recovery ID, closes Lost and credits the finder once. Found stays Open and becomes ineligible for another recovery.
6. The owner of an Open listing can call `POST /api/listings/{id}/withdraw` with its expected revision. Withdrawal closes the listing and invalidates outstanding decisions without creating a recovery or award.

`GET /api/listings/{id}/suggestions` requires a bearer token and returns **501 Not Implemented**. The manual decision endpoints accept the two listing IDs without requiring a generated suggestion.

## Edit an open report

Read the current details and revision with `GET /api/listings/{id}`. Send `PUT /api/listings/{id}` with the owner's bearer token, `expectedRevision`, `title`, `description`, `occurredOn`, `categoryIds` and `traits`. Include `colour`, `location` and the pin coordinates as applicable. At least one category is required. Existing text-only reports can keep their landmark. A save returns 204. A stale revision returns 409. Changed details invalidate unconfirmed decisions within the edit transaction. An identical save preserves the revision and matches.

## HTTP contract

| Method | Route | Success | Other outcomes |
| --- | --- | --- | --- |
| GET | `/api/categories` | 200: array of `{id,name}`, sorted by name then ID | 500: unexpected failure |
| GET | `/api/listings` | 200: `{items,totalCount,currentPage,pageSize}` | 400: invalid filters/paging |
| GET | `/api/listings/{id:guid}` | 200: listing details | 400: empty GUID; 404: malformed route GUID, missing, Draft or Closed |

List query parameters: `type=Lost` or `Found`, optional `categoryId=<guid>`, zero-based
`pageIndex=0` and `pageSize=10` (maximum 100). Type, category and area filters combine with AND. For an area, supply `latitude`, `longitude` and `radiusMeters` together (1–50000 metres).
Results order by PublishedAt descending, then Id for deterministic page boundaries.
An unknown category or a page beyond the end returns an empty items array; totalCount
still describes the filtered Open records. Invalid enum/GUID text is rejected by model
binding; semantic errors go through the FluentValidation pipeline. Shared Result adapters
produce ProblemDetails for 400/404; unexpected errors use the shared generic 500 handler.

Use `GET /api/listings?authorId={id}` for a public author profile. The response uses the board’s standard pagination and visibility rules.

Summaries contain ID/type/title/location/occurrence/publication date, categories and
optional photo metadata. Details also include the author ID, description, colour, traits and content
revision. The report page uses the author ID to fetch the public byline from Auth. Photo metadata contains only ID/format/byte size/revision. No private BlobKey,
image URL or file bytes are included in the JSON. Anonymous clients can request `GET /api/listings/{id}/photo` for the original JPEG/PNG, or add `?preview=true` for a JPEG scaled proportionally to at most 480 pixels per side. Both variants return 404 for missing payloads, Draft or Closed listings. Returning metadata does not imply an uploaded image.

## Local setup

For three API replicas and PostgreSQL in local Kubernetes, use the
[Kubernetes runbook](../../../../deploy/kubernetes/README.md). It documents separate
image build/load, Secret/configuration setup, migration Job, optional seed, fixed-port access,
pod recovery and data removal. The default Dockerfile target still builds the API;
`--target migrations` builds the EF bundle used only by the explicit Job.
Apply migrations before running the API.
Apply AddListingsOutbox before updated seeding. The seed now commits new fixtures and
notification metadata atomically through the shared unit of work; unchanged fixtures
do not generate historical Outbox rows. A separate
[worker](../SmartLost.ListingsService.Worker/README.md) inspects pending rows by default;
Kubernetes selects Publish to send them to RabbitMQ with confirmations. The API itself
does not connect to RabbitMQ, and Matching consumption is not implemented.
The local URL is `http://localhost:5082/swagger`, using NodePort 30081 plus Kind's
loopback host mapping. The base Service remains ClusterIP; other services stay unexposed.

The canonical local connection file is now beside this API. Infrastructure links that
same file to its output for EF CLI; both consume `ConnectionStrings:ListingsDatabase`.
The previous generated local Infrastructure settings were moved to this location when
introducing the API. Only sanitized example JSON is versioned; local settings are excluded from API publish. Environment variables
such as `ConnectionStrings__ListingsDatabase` override local settings.

From the repository root, copy without overwriting existing local credentials:

```sh
cp -n src/Services/Listings/SmartLost.ListingsService.Api/appsettings.example.json src/Services/Listings/SmartLost.ListingsService.Api/appsettings.json
```

Set the database password to match the ignored Listings .env, start the
[database-only Compose stack](../SmartLost.ListingsService.Infrastructure/README.md#local-database-and-configuration),
then explicitly apply its checked-in migration:

```sh
dotnet tool restore
dotnet ef database update --project src/Services/Listings/SmartLost.ListingsService.Infrastructure --startup-project src/Services/Listings/SmartLost.ListingsService.Infrastructure --context ListingsDbContext
dotnet run --project src/Services/Listings/SmartLost.ListingsService.Api --launch-profile http
```

The http launch profile uses **http://localhost:5081** in Development. Swagger UI is at
**http://localhost:5081/swagger/index.html** and OpenAPI at `/openapi/v1.json`, both
Development-only. The launch profile requests opening `/swagger` in a browser when the
launching IDE/tool supports it. The UI loads the `SmartLost Listings API` v1 document
and allows trying all three public GET endpoints without authentication.
Outside Development the API enables HTTPS redirection; the hosting environment supplies
HTTPS configuration. The local Docker stack below runs in Development; no cloud deployment exists.
Startup does not create databases or apply migrations.

## Docker API and database

The [multi-stage Dockerfile](Dockerfile) uses a repository-root build context, locked
restore with SDK 10.0.401 and an ASP.NET 10.0.15 runtime. Both base images are pinned by
multi-platform manifest digest. The final image runs as the built-in non-root `app` user;
the root `.dockerignore` and publish settings exclude local credentials/settings.

The runtime stage also updates inherited Ubuntu `apt` and `libapt-pkg6.0t64` over HTTPS,
requires both versions to be at least `2.8.4ubuntu0.1` for
[USN-8996-1](https://ubuntu.com/security/notices/USN-8996-1) and removes package lists.
This is a targeted OS package update on top of the pinned base, not a NuGet dependency
change or scan exclusion. Builds fail if the fixed packages are unavailable; CI's
HIGH/CRITICAL and secret-scan gates remain active.
The runtime was raised from 10.0.12 to 10.0.14 to incorporate .NET security fixes,
including [GHSA-p3jp-9v83-76w9](https://github.com/dotnet/runtime/security/advisories/GHSA-p3jp-9v83-76w9).
The current API and migration targets use 10.0.15, replacing 10.0.14 after the local
Kubernetes image scan identified CVE-2026-114146, CVE-2026-114147 and CVE-2026-114149.

Configure the ignored root `.env` for the PostgreSQL container, start the database
and apply the existing migration as described above. Create separate Docker API settings
from the repository root (preserve an existing local file):

```sh
cp -n src/Services/Listings/SmartLost.ListingsService.Api/appsettings.Docker.example.json src/Services/Listings/SmartLost.ListingsService.Api/appsettings.Docker.json
```

Set `ConnectionStrings:ListingsDatabase` in that JSON to `Host=listings-db;Port=5432`
and the same database password configured in the root `.env`. The example supplies the database
and username; replace only the local password placeholder. Then validate/start:

```sh
docker compose config --quiet
docker compose up -d --build listings-service
```

[Root docker-compose.yml](../../../../docker-compose.yml) manages `listings-service`
and `listings-db` alongside Auth and Matching in one project. Its container listens on 8080 and publishes **127.0.0.1:5081**, so Swagger remains
at **http://localhost:5081/swagger**. Stop any locally running API using this port before
starting the container. Compose waits for database health before starting the API;
it does not check schema readiness or apply migrations.

Compose mounts the ignored `appsettings.Docker.json` read-only at `/app/appsettings.json`,
matching the Auth/Matching container convention. A missing file fails container creation
instead of creating an empty directory. The root `.env` supplies the PostgreSQL password;
Compose no longer injects the API connection string or seed toggle. Keep the JSON password
in sync with the existing database password; changing either file does not rotate an
existing database volume's credentials. Local JSON settings are excluded from the image
and publish output, and Docker settings are excluded from API/Infrastructure build output.
Host-side EF/seed tools still use `Host=localhost;Port=5433` from local settings.

The root Compose file sets Development explicitly so Swagger is available. Seed is off by default.
To run the same idempotent seed against the running migrated database using the built
image, without publishing a second HTTP listener:

```sh
docker compose run --rm --no-deps listings-service --SeedData:Only=true
```

Inspect Listings logs, stop just Listings, or remove the entire shared stack:

```sh
docker compose logs --tail 100 listings-service
docker compose stop listings-service listings-db
docker compose down
# Destructive: also deletes Compose-managed database volumes for the whole stack.
docker compose down --volumes
```

`stop` preserves containers and data; `down` removes containers/network and preserves
volumes. `down` applies to the entire root stack. `down --volumes` removes managed
volumes but preserves adopted external ones. To start only the database, use
`docker compose up -d --wait listings-db`.

For an existing standalone Listings volume, set LISTINGS_POSTGRES_VOLUME to its actual
name and LISTINGS_POSTGRES_VOLUME_EXTERNAL=true in the root `.env`. The current setup
reuses listings_listings-db-data without moving data. Fresh setups leave these optional
settings unset and Compose creates a managed volume. The obsolete per-service Compose
files were removed.
The Auth root Compose stack is independent; no service calls or shared databases are added.

## Optional development fixtures

After applying the migration, run the standalone [seed script](../seed.sh) from the
repository root:

```sh
sh src/Services/Listings/seed.sh
```

It builds/runs the API project in Release with `--environment Development
--SeedData:Only=true`, reuses its normal connection configuration, seeds and exits without
starting an HTTP listener or opening Swagger. It never prints credentials or migrates
the database. A missing database/schema fails with a nonzero exit code. The script resolves
its own directory and also works when called by absolute path from another directory.
On Windows, run it in Git Bash or use the equivalent native command:

```sh
dotnet run --project src/Services/Listings/SmartLost.ListingsService.Api --configuration Release --no-launch-profile -- --environment Development --SeedData:Only=true
```

To seed during Development API startup and keep serving HTTP instead:

```sh
dotnet run --project src/Services/Listings/SmartLost.ListingsService.Api --launch-profile http -- --SeedData:Enabled=true
```

The Development-only seeder creates/reuses backpack, wallet and keys categories and
creates six fictional listings: two Lost/two Found Open, one Draft and one Withdrawn.
One listing has metadata-only photo information; no file is uploaded. Two fixed fictional
Auth author GUIDs are logical references, not real accounts. Repeated sequential seed
runs preserve records matched by seed author/title and do not duplicate fixtures.
Seeding commits its data in a transaction and never migrates the database. The flag is
off by default and ignored outside Development; explicit `SeedData:Only=true` outside
Development is rejected. There is no public seed endpoint. If an API instance is already
running, its categories cache may retain the previous catalog for up to 300 seconds;
restart that instance or wait for expiry after running the separate seed command.

Try the read flows:

```sh
curl http://localhost:5081/api/categories
curl 'http://localhost:5081/api/listings?type=Lost&pageIndex=0&pageSize=2'
```

Use a returned category/listing ID for category-filter or detail requests. Seed execution
is opt-in; the four Open fixtures are visible, while the other two return 404 by ID.
See [Application CQRS](../SmartLost.ListingsService.Application/README.md),
[communication diagrams](../COMMUNICATION.md) and [service overview](../README.md).

[Query cache details and observation commands](../../../../docs/QUERY_CACHING.md) describe
the opt-in pipeline, cache debug logs, the shared Redis store and TTL consistency.

## Local verification

Startup composition separates `Program.BuildApplication` from `RunApplicationAsync`;
Main owns and disposes the application. HTTP tests use WebApplicationFactory normally,
while seed-only tests own the unstarted application directly and assert no host-start
notification, seed row counts and the exact Production rejection. This avoids the race
between WebApplicationFactory's deferred host startup and seed-only disposal. Command-line
flags, the Development-only guard, routes and database ownership remain unchanged.

Verified on 2026-11-17: full Release build with CI settings and formatting passed;
all 85 Listings unit tests passed in ten consecutive fresh Coverlet runs (850 test
executions, no skipped/failed tests), and seven PostgreSQL/RabbitMQ integration cases
passed. The unchanged CI coverage rules passed with fresh Listings and unchanged-project
reports: 96.01% overall, 99.70% changed lines against the origin/main merge base plus
this working-tree patch. The API Docker image built successfully. Test execution was
local macOS; Windows/GitHub-hosted validation was not run for this fix.

On 2026-11-09, the JSON bind change passed merged Compose validation, Release publish,
Docker image build and a temporary non-root API check with Swagger/OpenAPI HTTP 200.
Docker settings were absent from API/Infrastructure build and publish output. The
container used the read-only JSON bind and was removed afterward; no database volume
or migration was changed. Application test suites were not rerun for this configuration change.

On 2026-11-04, Release build with warnings as errors, info-severity format verification,
78 Listings unit tests and three PostgreSQL integration tests passed. Both Swagger UI and
its JavaScript configuration/document were checked over HTTP, including all three GET
routes. The standalone seed script ran twice against the migrated local PostgreSQL 16
container: three categories, six listings and one photo-metadata row remained, with no
INSERTs on the second run and no HTTP listener started by either run. Public reads
returned three categories and four Open listings. No hosted CI/cloud run was performed.

The Docker image and merged Compose configuration were also built/validated locally on
2026-11-04. An image-based seed run preserved existing fixtures and exited without HTTP.
Because the local dotnet API occupied 5081, a temporary container was checked on loopback
5082: Swagger/OpenAPI, categories, filtered Lost listings and details all returned 200;
two category requests produced one SELECT. Its runtime UID was 1654 and no appsettings
JSON existed in `/app`. The temporary container and the unstarted conflicting API
container were removed afterward; the existing database/volume and local API were preserved.
The normal Compose mapping remains 5081. Image security scanning was not performed in
that 2026-11-04 check.

On 2026-11-06 the repaired Linux/arm64 image was rebuilt with ASP.NET/.NET runtime
10.0.14 and both APT packages at `2.8.4ubuntu0.1`. Trivy 0.74.0 image scanning passed
with no HIGH/CRITICAL vulnerabilities or secrets, and the repository filesystem scan
passed without HIGH/CRITICAL dependency/configuration findings. Swagger/OpenAPI returned
200 from a temporary container on loopback 5082, which was removed afterward. The
temporary check did not connect to an application database. Hosted CI validation is separate.
