# Matching validation

## Authenticated journeys

The broker-backed tests upload real JPEG payloads with a signed owner JWT, patch
and publish each draft, and drive the real Listings Outbox processor. The
processor records delivery after RabbitMQ confirms it. The hosted Matching
consumer applies the snapshot, the hosted publication worker fetches the exact
original photo from Listings, and the hosted focus worker prepares confirmed
crops. Both services use migrated PostgreSQL databases and Matching ranks with
pgvector. TestServer carries HTTP between the services and the test client.
Only the model calls use deterministic doubles. The tests do not seed the
journey projections or vectors.

| Journey | Assertions |
| --- | --- |
| Two pages with Lost and Found in each direction | 10 distinct items per page, readable authenticated thumbnails, 20 dismissals, `CaughtUp`, then the 21st published item appears after its embedding is ready. |
| Busy background and confirmed crop | Weak initial scores, a previously off-page item moves to rank one, an old cursor returns 409, dismissed items stay hidden, and paging makes no model calls. |
| Qwen and DINOv3 outages | Publication, ordinary search and manual focus work with the Qwen adapter offline. With DINOv3 offline, publication still succeeds, the new source reports `Pending` during inference then `Failed` after its attempts are exhausted, and ready items remain searchable. |

Run these cases from the repository root with Docker:

```sh
dotnet test tests/Matching/SmartLost.MatchingService.IntegrationTests/SmartLost.MatchingService.IntegrationTests.csproj \
  -c Release --filter FullyQualifiedName~BrokerJourney
```

The outage fixture uses one attempt to test the terminal state without waiting
through the deployment retry interval. It verifies adapter outages and application
state, not a live laptop network outage.

## Exact search latency

Measured locally on 2026-11-28 using an Apple M4 (10 logical CPUs, 16 GiB RAM),
macOS 27.0, Docker Desktop 29.8.1 (aarch64, 10 vCPUs, 7.75 GiB available to Docker),
.NET SDK 10.0.401, PostgreSQL 16.16 and pgvector 0.8.7. Each pool had 1,000 or
10,000 eligible opposite-type candidates with dense 1,024-dimensional normalized
vectors. Data and threshold-free ranking were deterministic. The benchmark
ran 5 warm-ups and 20 sequential measured requests per case with application
logging disabled.

All values are **milliseconds, p50 / p95**. Database time sums the durations
reported by EF for SQL reader execution across both services per HTTP request.
This includes database round trips and is not server-only execution time. HTTP
time covers the signed Listings request through response deserialization and
includes all internal Matching calls via in-process TestServer. It excludes model
inference, uploads, thumbnail downloads and an external network hop.

| Eligible candidates | Request | Matching DB | Listings DB | Total DB | End to end | SQL calls (Matching + Listings) |
| ---: | --- | ---: | ---: | ---: | ---: | ---: |
| 1,000 | Page one | 16.80 / 17.35 | 1.84 / 2.15 | 18.63 / 19.27 | 21.58 / 23.03 | 1 + 2 |
| 1,000 | Page two | 23.24 / 23.75 | 1.71 / 2.09 | 25.17 / 25.54 | 27.76 / 32.93 | 1 + 2 |
| 1,000 | 100 highest-ranked candidates dismissed | 247.43 / 254.30 | 11.14 / 12.40 | 258.77 / 266.26 | 275.43 / 293.68 | 11 + 12 |
| 10,000 | Page one | 154.51 / 157.21 | 1.81 / 2.01 | 156.36 / 159.19 | 159.97 / 163.37 | 1 + 2 |
| 10,000 | Page two | 224.48 / 233.61 | 1.88 / 2.17 | 226.36 / 235.38 | 229.49 / 239.17 | 1 + 2 |
| 10,000 | 100 highest-ranked candidates dismissed | 2,421.35 / 2,538.75 | 13.26 / 15.36 | 2,434.49 / 2,553.82 | 2,459.53 / 2,575.98 | 11 + 12 |

Every case returned the expected ten IDs. Dismissals are checked in Listings
after ranking, so filling that page takes eleven exact Matching queries. Database
time on the Matching side accounts for most of the increase at 10,000 vectors.

```sh
SMARTLOST_SEARCH_BENCHMARK=1 dotnet test \
  tests/Matching/SmartLost.MatchingService.IntegrationTests/SmartLost.MatchingService.IntegrationTests.csproj \
  -c Release --filter FullyQualifiedName~BenchmarkExactSearch --logger 'console;verbosity=normal'
```

The benchmark is opt-in and publishes its measurements as `BENCH` lines.

## Real ONNX retrieval

The evaluation uses known physical object identities and viewpoint photos from
[Columbia COIL-100](https://www.cs.columbia.edu/CAVE/software/softlib/coil-100.php).
The photographed foregrounds were composited onto independently generated busy
backgrounds. The 20-object gallery includes similar-looking toy cars, mugs and
cans. It uses 0-degree reference views. Eight held-out views at 45, 90, 135 or
180 degrees act as queries. The reference crop uses the known foreground bounds
plus four pixels of context to represent a correctly confirmed selection. Each
variant uses the real `onnx-community/dinov3-vitl16-pretrain-lvd1689m-ONNX` CPU
runner with `rgb-rescale-bilinear-antialias-f32-v2` preprocessing and exact cosine
ranking. This small controlled retrieval check uses composited backgrounds and
offline crop extraction. The broker journey separately checks confirmation
through the application.

| Physical object ID | Query angle | Full-photo rank | Reference-crop rank |
| ---: | ---: | ---: | ---: |
| 6 | 45° | 2 | 1 |
| 8 | 90° | 2 | 1 |
| 15 | 135° | 2 | 1 |
| 10 | 180° | 1 | 1 |
| 16 | 45° | 1 | 1 |
| 81 | 90° | 1 | 1 |
| 49 | 135° | 1 | 1 |
| 62 | 180° | 1 | 1 |

Top-ten retrieval was **8/8 in both conditions**. Top-one retrieval was **5/8
for full photos and 8/8 for reference crops**. The same gallery and queries were
used for both runs.

A separate live Qwen3-VL-4B CPU localization smoke test on object 6 at 45°
returned `[450, 450, 650, 650]` in 11.9 seconds. That box passed shape validation
and had zero overlap with the known foreground box, approximately
`[513, 255, 779, 445]` in the same coordinates. The retrieval figures above use
the reference boxes. A single localization example does not establish a
Qwen accuracy rate.

Reproduce with the existing DinoVision runner and its model configuration:

```sh
python3 -m venv /tmp/smartlost-quality
/tmp/smartlost-quality/bin/python -m pip install Pillow numpy
curl -fL 'https://www.cs.columbia.edu/CAVE/databases/SLAM_coil-20_coil-100/coil-100/coil-100.zip' \
  -o /tmp/coil-100.zip
/tmp/smartlost-quality/bin/python AIModels/DINOv3-ViTL16-ONNX/Validation/evaluate_suggestions.py \
  --archive /tmp/coil-100.zip \
  --runner AIModels/DINOv3-ViTL16-ONNX/bin/Release/net10.0/DinoVision.dll \
  --output /tmp/smartlost-quality-results
```

The output directory must be new. It contains the full and cropped images and
`quality-results.json` with per-object ranks and top-ten counts.

## Repository checks

The locked root restore, Release build with warnings as errors, and
`dotnet format Aset.slnx --no-restore --verify-no-changes --severity info` passed.
All 481 unit tests and 64 Docker integration tests passed. The default
integration run skipped the opt-in benchmark, which passed in its separate run.
The native DINOv3 and Qwen runners were exercised locally.

Local Coverlet results used the repository's `coverage.runsettings` and unioned
line hits across all four unit suites. The same four reports give different
changed-line results depending on the comparison base.

| Scope | Covered executable lines | Result against strictly above 80% |
| --- | ---: | --- |
| Overall | 13,831 / 14,627 (94.56%) | Pass |
| Working tree against local HEAD `926ca5c`, including the uncommitted focus implementation | 555 / 817 (67.93%) | Below gate |
| Working tree against `origin/main` `63a6a6b`, including the branch's preceding work | 2,468 / 2,840 (86.90%) | Pass |

The coverage comparison is a local calculation from Cobertura reports. Hosted
CI, production network latency, concurrent load and natural-background field
accuracy remain unverified.

## Repeat in Swagger

The current owner feed returns up to three same-category results per page. The earlier
journey measurements above used ten-result pages. See the
[category-first evaluation](MATCHING_CATEGORY_EVALUATION.md) for the current behavior.

1. Start the [local Kind environment](../deploy/kubernetes/README.md). Apply the
   current Listings and Matching migrations and check that Matching consumes
   listing snapshots. Configure the AI runtime for live embeddings. The tests
   above supply deterministic outcomes without loading models.
2. Use two confirmed accounts. In [Auth Swagger](http://localhost:5080/swagger),
   call `POST /api/auth/login` and copy each access token. In
   [Listings Swagger](http://localhost:5082/swagger), authorize with the token
   for the account making the request.
3. Fetch `GET /api/categories` for a category ID. Upload a JPEG or PNG with
   `POST /api/listings/drafts`. Set multipart `type` to `Lost` or `Found`
   and attach `photo`. Note `listingId`, `revision`, `photoId` and
   `photoRevision`.
4. Use `PATCH /api/listings/drafts/{id}` with the upload's `expectedRevision`,
   title, description, location, occurrence date and `categoryIds`. Then call
   `POST /api/listings/drafts/{id}/publish` with the revision returned by PATCH.
   Publish the opposite-side items using the other account.
5. Return to the source owner's token. Poll `GET /api/listings/{id}/suggestions`
   until it reports `Ready` or `CaughtUp`. If it reports `Failed`, preparation
   exhausted its attempts. Copy each `thumbnailUrl` and send an
   authenticated GET. For page two pass the returned `nextCursor` as `cursor`.
6. For each reviewed item, send
   `PUT /api/listings/{id}/suggestions/{candidateId}/dismissal` with
   `sourcePhotoId`, `sourcePhotoRevision`, `candidatePhotoId`, and
   `candidatePhotoRevision` from the response. A fresh GET without a cursor
   reports `CaughtUp` when the visible pool is exhausted. Publish another
   opposite-type item and repeat that fresh GET after its embedding has finished.
7. To refine focus, use the [focus operations](../src/Services/Listings/SmartLost.ListingsService.Api/README.md#focus-on-my-item).
   Fetch the upright original at `GET /api/listings/{id}/focus/{photoId}/{revision}/photo`.
   Optionally POST to `/proposals`. PUT to `/selection` with a UUID
   `operationId`, current `expectedSelectionId` (or null on first use), and
   `box` measured from top left on the 0–1000 coordinate system. Poll focus
   status with `?operationId={operationId}`. When it is `Ready` and
   `activeCropId` matches, restart suggestions without the old cursor.

The [published-suggestions performance report](MATCHING_PERFORMANCE.md) records the
subsequent before/after ranking, thumbnails, backfill and Outbox measurements.
