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

## Handover chat

After the Found owner approves a match, either participant can use
`GET /api/match-decisions/{decisionId}/messages` for the latest 30 messages in chronological order.
Use `before` with the first message ID for older pages or `after` with the last ID for newer messages.
Keep the string IDs intact. The response includes `items` and `hasEarlier`.

Send a plain-text message with `POST /api/match-decisions/{decisionId}/messages` and a JSON body containing
`clientMessageId` (a client-generated UUID) and `text` (1–1,000 characters). A successful send returns 204.
Use the same client message ID to retry an uncertain send. Both endpoints accept the owner’s JWT or
authenticated browser session. They return 404 for nonparticipants and 409 while approval is pending
or after recovery, cancellation or invalidation. Closed chat messages remain stored in Listings and are
inaccessible through these endpoints.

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
4. As the Lost owner, send `POST /api/listings/{lostId}/match-decisions` with `foundListingId`, `lostRevision`, `foundRevision` and `choice: "Request"`. The response contains `decisionId` and `Requested`. New requests leave both reports available. The former `Accept` input also creates a request.
5. The Found owner can find incoming requests using `GET /api/listings/{foundId}/match-decisions` and then call `POST /api/match-decisions/{decisionId}/approve` or `/reject`. Neither action takes a body. Approval returns `Accepted` and reserves both reports. A competing approval or stale decision returns 409. Owners can also read statuses from their own Lost report. Other users receive 404.
6. The Lost owner can cancel a pending or accepted request with `POST /api/match-decisions/{decisionId}/cancel-acceptance`. After approval and physical handover, the Lost owner sends `POST /api/match-decisions/{decisionId}/confirm-recovery`. Confirmation returns a recovery ID, closes Lost, consumes Found eligibility, closes competing requests and awards the finder once. Found remains Open.
7. Withdrawing an Open report closes it, invalidates outstanding decisions and releases any pair reservation. The withdrawal creates no recovery or award.

Existing unconfirmed reservations created by a Lost owner appear as requests awaiting the finder. They keep their reservations until the finder rejects, the Lost owner cancels or a listing change invalidates them. Completed recoveries remain readable.

## Suggestions and Not my item

Use the Lost report owner's bearer token for `GET /api/listings/{id}/suggestions` to
review Found candidates. The Found incident date can be up to 30 days before the Lost
incident date, inclusive. Listings applies that eligibility rule to the feed, thumbnails
and dismissals. Feed, updates, thumbnails and dismissals return 404 for a Found
source. The response includes `sourceRevision`, `sourcePhoto`, `items`, `nextCursor`, and
`hasUnreviewed` and `hasMoreCandidates`. Each item includes the listing ID and revision, title, current photo metadata,
visual `similarity`, a separate ranking `matchScore`, and a relative `thumbnailUrl`. Fetch the thumbnail with the same bearer
token. A withdrawn listing or stale candidate photo reference returns 404. Every request
checks current access. Warm requests read the rendered thumbnail from a per-replica cache.

Pages contain zero to three distinct reviewable results in Matching’s TF-IDF and DINO
order. The default work budget is three internal ten-candidate batches per public request,
including refills after dismissals and withdrawals. Listings charges each batch requested
in a Matching call. If three visible items are found before the end of a batch, their
last per-item position determines where the next page starts.

An HTTP 200 page may have `status: "Ready"`, `items: []`, `hasUnreviewed: false` and a
non-null `nextCursor`. Show **Load more** whenever `hasMoreCandidates` is true (equivalently,
whenever `nextCursor` is present). That means there are more ranked candidates to examine.
It gives no guarantee of another visible suggestion. For example, with the first 30
dismissed and candidate 31 eligible, the first page is empty and the next page can
show candidate 31. Pass the cursor unchanged. Refresh without a cursor to discover newer
listings. An exhausted empty search reports `CaughtUp` on a fresh visit or `EndOfResults`
on continuation. Invalid and expired cursors return 400 and 409 respectively.

The `listing-suggestions` token bucket applies only to this GET, including continuation
requests. It runs after authorization and before reading the listing or calling Matching.
An authenticated user’s stable ID shares a budget across listing IDs. These settings
control the work budget and the rate limit.

| Configuration key | Default | Meaning |
| --- | --- | --- |
| `ListingSuggestions:MaxBatchesPerRequest` | `3` | Internal 10-candidate batches per public request, 1–100 |
| `RateLimiting:Policies:listing-suggestions:Capacity` | `5` | Burst tokens per owner |
| `RateLimiting:Policies:listing-suggestions:RefillInterval` | `00:00:02` | Time between refills of one token |

With `ConnectionStrings:Redis`, replicas of the same service and environment share
one bucket per policy and user. The atomic operation uses Redis time. A Redis outage
returns HTTP 503 with `Retry-After` and skips the feed work. When Redis is unconfigured,
the bucket is process-local, suitable for single-process development. Configure all replicas
with the same Redis database and policy values.

A depleted bucket returns HTTP 429 with a Problem Details body and `Retry-After`
in whole seconds, rounded up. The request does zero Listings and Matching reads.
An Angular client should keep the current page and the exact requested cursor in its
429 handler, then retry that same URL after the header delay. Budget exhaustion within an
accepted request returns a 200 continuation.

In the Angular client, enable **Load more** with `page.nextCursor !== null`. This
condition applies even when `page.items.length === 0`. The request can be retried
with the same immutable query parameters.

A Lost owner can check for additions using `GET /api/listings/{id}/suggestions/updates`.
It returns a `version` as a decimal string for the current listing revision. A newer
version than the one observed before a fresh search can be shown as an update while
the user continues to view the current page. Zero can be returned before Matching
has prepared the source or found any additions. The check verifies the listing's
ownership, eligibility and current photo before and after the internal call. Missing
or ineligible sources return 404, a revision conflict returns 409 and a Matching
failure returns 503. It uses a separate `listing-suggestion-updates` token bucket
with the same defaults and independent `Capacity` and `RefillInterval` settings.

```typescript
// ListingsApi method. Import HttpErrorResponse and HttpParams from @angular/common/http,
// and retry, throwError and timer from rxjs.
suggestions(id: string, cursor: string | null) {
  const params = cursor === null ? new HttpParams() : new HttpParams().set('cursor', cursor);
  return this.http
    .get<SuggestionFeed>(`/api/listings/${encodeURIComponent(id)}/suggestions`, { params })
    .pipe(retry({
      count: 1,
      delay: (error: HttpErrorResponse) => {
        const delay = Number(error.headers.get('Retry-After'));
        return error.status === 429 && Number.isFinite(delay) && delay > 0
          ? timer(delay * 1000)
          : throwError(() => error);
      }
    }));
}
```

`Pending` means the source projection, lexical index or photo vector is still being prepared.
`Failed` means photo preparation exhausted its attempts. `Unavailable` means the source
cannot participate.

To dismiss a result, send `PUT /api/listings/{id}/suggestions/{candidateId}/dismissal`
with `sourcePhotoId`, `sourcePhotoRevision`, `candidatePhotoId`, and
`candidatePhotoRevision` from the feed. A successful call or retry of the same
current photo pair returns 204. The action applies to the owner and ordered pair.
Crop refinements that retain the original photo identity preserve the dismissal.
Replacing either original lets the owner review the pair again. Reading the feed
leaves review history unchanged. Match decisions and recoveries use their own endpoints.

## Edit an open report

Read the current details and revision with `GET /api/listings/{id}`. Send `PUT /api/listings/{id}` with the owner's bearer token, `expectedRevision`, `title`, `description`, `occurredOn`, `categoryIds` and `traits`. Include `colour`, `location` and the pin coordinates as applicable. At least one category is required. Existing text-only reports can keep their landmark. A save returns 204. A stale revision returns 409. Changed details invalidate unconfirmed decisions within the edit transaction. An identical save preserves the revision and matches.

## HTTP contract

| Method | Route | Success | Other outcomes |
| --- | --- | --- | --- |
| GET | `/api/categories` | 200: array of `{id,name,broadClass}`, sorted by name then ID | 500: unexpected failure |
| GET | `/api/listings` | 200: `{items,totalCount,currentPage,pageSize}` | 400: invalid filters/paging |
| GET | `/api/listings/mine` | 200: owner-only paginated items | 401: missing or invalid token |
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
image URL or file bytes are included in the JSON. Anonymous clients can request `GET /api/listings/{id}/photo` for a full-resolution JPEG or PNG in the uploaded format, or add `?preview=true` for a JPEG scaled proportionally to at most 480 pixels per side. Both variants apply the stored orientation to the pixels and re-encode the image without uploaded metadata such as EXIF/GPS. Full PNG responses retain transparency. Both variants return 404 for missing or unreadable payloads and for Draft or Closed listings. Listings retains the original for authorized draft reads and internal analysis.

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

## Focus on my item

These owner-only operations are available in Development Swagger for Lost and Found
drafts and published listings.
Use the bearer token and the current photo ID and revision from the draft details or
suggestions response. The base path below is
`/api/listings/{listingId}/focus/{photoId}/{revision}`.

| Method and suffix | Use |
| --- | --- |
| GET `/photo` | Open the correctly oriented original preview. Its visible bounds define the coordinates. |
| POST `/proposals` | Submit an optional Qwen localization job with a client-generated `operationId` and a `hint` of up to 160 characters. |
| GET `?operationId={id}` | Poll the job. A successful proposal returns up to three boxes. `Failed` and an empty box list both allow manual selection. Omit the parameter to read the selected and active crop IDs. |
| PUT `/selection` | Confirm a suggested, adjusted, or manually drawn box with a new `operationId`. Supply the current `selectedCropId` as `expectedSelectionId`, or `null` on the first confirmation. |

Coordinates are **integer edges from 0 to 1000** on each axis, measured from the
top left of the upright image. Right and bottom are exclusive. A confirmation body
can look like this. Generate a new UUID for a new selection.

```json
{
  "operationId": "0b554ff1-d8ca-4aff-ada2-e94f65368199",
  "expectedSelectionId": null,
  "box": { "left": 250, "top": 150, "right": 800, "bottom": 875 }
}
```

Poll the same operation until it is `Ready` and its ID equals `activeCropId`.
While work is pending or failed, suggestions continue with the last ready representation,
or the whole photo when there is no active crop. The preview and thumbnails display
the original. A 409 on confirmation means the selected crop changed. Reload the
status before submitting a different confirmation. Resend the identical confirmation
and operation ID to retry a failed job. Once the crop is active, refresh suggestions
without the old cursor. Prior dismissals for the same original photos still apply.
