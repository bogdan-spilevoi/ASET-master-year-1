# SmartLost — campus lost and found

A learning project for a campus lost-and-found application that will suggest matches between
listings using editable image-derived categories and photo similarity, with credibility points
for confirmed recoveries. Qwen3-VL-4B-Instruct is selected for traits/categories and DINOv3
ViT-L/16 for image similarity. The selected stack is .NET 10, Angular and PostgreSQL, with
local model inference (ONNX Runtime verified in a standalone CPU experiment; optional NVIDIA CUDA execution is configured but not locally inferred yet; Matching can call the laptop inference API) and planned Azure Blob Storage. Uploaded draft photos currently live in Listings PostgreSQL. Auth, Listings and Matching have separate APIs and service-owned PostgreSQL databases.
Listings supports authenticated draft uploads and public CQRS reads; Matching ranks suggestions and profiles operations using
configurable HTTP inference and development-only test endpoints.

## Architecture

In the local cluster, the [Angular web application](frontend/) runs behind Nginx. Browsers use one origin for the UI, Auth and Listings. Backend calls to Matching stay inside the service boundary.

The intended architecture separates services by responsibility, with each service owning its
data and communicating through explicit contracts. `SmartLost.AuthService.Api` currently implements that
split with API, Application, Domain and Infrastructure projects, a dedicated PostgreSQL
database connection and JWT issuance. Listings implements its Domain model, EF persistence/migrations
and MediatR handlers for draft creation and three public HTTP reads. Matching implements Domain, use cases,
EF persistence and development-only test endpoints, with shared profiling and authenticated HTTP inference on laptop-hosted models. Matching has a service-authenticated client for private Listings photo reads. Automated tests use simulated inference adapters.

The [SmartLost project description](docs/SMARTLOST.md) documents the proposed Listings and
Matching services, their data ownership, C4 diagrams, publication/matching flows and credibility
rules. Their network workflows remain a design proposal. Listings now has service-owned
EF mappings, service-owned migrations and [conventional Domain entities](src/Services/Listings/SmartLost.ListingsService.Domain/README.md)
maintained manually, with shared AggregateRoot/Entity bases and guarded partial methods.
NMF remains separate for modeling/XMI; Domain has no NMF dependency or code-generation step. [EF verification](docs/LISTINGS_EF_COMPATIBILITY.md) exercises the checked-in
Infrastructure model/migration without a running Listings API.

Application depends on Domain and its repository/security abstractions; Infrastructure
implements those abstractions. API composes the service. Domain uses framework-free Core
building blocks, Application uses MediatR/validation building blocks, and API uses the
ASP.NET result adapter. Listings Domain also uses the framework-free shared Listings contract.
Shared libraries never depend on a microservice or own its data.
Repository build configuration applies to microservice projects in the [solution](Aset.slnx).
The solution groups match the physical directories, so Rider's solution view and
VS Code's file explorer show the same service boundaries:

```text
src/
  Contracts/
    SmartLost.Contracts.Listings/  # Shared Lost/Found enum; no implementation dependencies
  Services/
    Auth/
      Auth.slnx        # Auth runtime projects, NMF Modeling, shared dependencies and Auth tests
      SmartLost.AuthService.*/
    Listings/
      Listings.slnx    # Read API/CQRS, Domain, EF, Outbox Inspect/Publish worker, Modeling and tests
      SmartLost.ListingsService.*/
    Matching/
      Matching.slnx    # Runtime layers, NMF Modeling, shared dependencies and unit/integration tests
      SmartLost.MatchingService.*/
  BuildingBlocks/
    BuildingBlocks.slnx
    SmartLost.BuildingBlocks.*/
tests/
  Auth/                # Auth unit and integration test projects
  BuildingBlocks/      # Shared-library unit test project
  Listings/            # Listings NMF/Domain/EF unit tests and PostgreSQL integration tests
  Matching/            # Matching model/runtime unit tests and PostgreSQL integration tests
```

Future services belong under `src/Services/<Service>/`, with tests under
`tests/<Service>/` and a focused `<Service>.slnx` beside the service projects.

| Solution | Scope |
| --- | --- |
| [Aset.slnx](Aset.slnx) | All backend projects and tests; the main CI entry point |
| [Auth.slnx](src/Services/Auth/Auth.slnx) | Five Auth runtime projects, NMF Modeling, four BuildingBlocks libraries and the two Auth test projects |
| [Listings.slnx](src/Services/Listings/Listings.slnx) | Listings read API/CQRS, Domain/Infrastructure, Outbox Inspect/Publish worker, NMF Modeling, five BuildingBlocks libraries, Listings contracts and unit/integration suites |
| [Matching.slnx](src/Services/Matching/Matching.slnx) | Four Matching runtime-layer projects, NMF Modeling, five BuildingBlocks libraries, Listings contracts and the Matching unit/integration suites |
| [BuildingBlocks.slnx](src/BuildingBlocks/BuildingBlocks.slnx) | Five shared libraries and their existing unit test project |

Solutions list the same `.csproj` files directly; they do not nest other solutions
or duplicate code. Tests stay physically under `tests/` and appear in the relevant
solution's `Tests` group. Open the focused solution to work on one area, or
`Aset.slnx` to work across the backend. The standalone AI solution remains separate.
Deployment is inactive; see the
[deployment plan](docs/DEPLOYMENT.md).

Listings and Matching have executable APIs, Domain models, EF persistence/migrations
and API containers. Matching prepares embeddings for published photos in the background and uses the same HTTP inference client for draft analysis and Development fixtures.
When a published Lost or Found photo becomes searchable, Matching compares it with eligible reports of the opposite type and records new photo pairs for both sides.
Neither service references the other service's implementation projects. Both use the
framework-free Listings contracts library for the runtime ListingType enum.
Listings and Auth have separate [NMF structural models](src/Services/Listings/SmartLost.ListingsService.Modeling/README.md)
and [Auth model documentation](src/Services/Auth/SmartLost.AuthService.Modeling/README.md).
They contain Ecore sources and generated NMeta/C# representations; Listings also has a sample
publication XMI and a confirmed-recovery XMI. Its seven model classes include decisions,
recoveries and credibility entries; these represent structure, not executable recovery
or point-awarding workflows. Runtime layers do not reference either Modeling project. The dedicated
[Listings unit suite](tests/Listings/SmartLost.ListingsService.UnitTests/README.md) and the Auth
unit suite check their respective models and collect generated-code coverage.

The [current hosting proposal](docs/AZURE_STUDENT_ARCHITECTURE.md) uses globally
distributed static frontend hosting, APIs and persistent data in Switzerland North,
with Qwen/DINOv3 on a local host through an authenticated HTTPS tunnel. It targets up to one month, accepts HTTP
cold starts and accounts for student free benefits shared with other applications.
Cloud deployment remains a proposal. Local Kind uses the authenticated laptop inference API.

The optional MediatR aspects can be combined in this order:
`Profiling -> ExceptionToResult -> Authorization -> Validation -> Caching -> Transaction -> Handler`.
Auth, Listings and Matching register profiling, authorization and caching in that order;
Auth register/login commands also enable transactions; Listings and Matching keep their
existing boundaries. Profiling observes every MediatR request. Authorization and
caching act only on attributed requests: currently Auth identity requires authorization
and Listings categories use caching. Matching caches only the input-only AI photo-analysis
step after reading the permitted photo on every request. Auth identity and Matching
suggestions remain uncached.
Service tests verify registration order, authorization before cache and per-request results.

### UML and C4 diagrams

Current service communication documentation lives beside each service:
[Auth](src/Services/Auth/COMMUNICATION.md),
[Listings](src/Services/Listings/COMMUNICATION.md) and
[Matching](src/Services/Matching/COMMUNICATION.md). Numbered arrows show interactions;
planned integrations are explicitly marked. Auth includes its outbox worker flow;
Listings documents current model-test interactions. Matching documents its HTTP, profiling, database and
laptop inference flows.
Keep these documents current with service changes, or add a specific review note when
communication is unchanged. CI requires the corresponding document change for service
code/configuration/test changes; shared BuildingBlocks/contracts implementation or root Compose
changes require reviewing all service diagrams. Reviewers verify semantic accuracy.

The six member pairs below contain the user-provided PNG exports and short English
explanations. Expand a pair to view its images; open an image at full size for details.
Some exports are partial or precede the local AI revision, as noted beside each pair.
The linked PlantUML sources and current hosting proposal describe the latest design.

<details>
<summary>Member 1 — Application goals and system context</summary>

**UML Use Case.** Actors, semester use cases and future extensions, including optional analysis and recovery credibility.

![Member 1 UML Use Case diagram](docs/diagrams/member-1/images/smartlost-use-case.png)

**C4 System Context.** SmartLost, campus users, deployment operator and external systems, with future participants marked.

![Member 1 C4 System Context diagram](docs/diagrams/member-1/images/smartlost-system-context.png)

**Export note.** The supplied context PNG predates the tunnel relay. The current context source includes it; local AI remains part of SmartLost.

[Explanation and editable sources](docs/diagrams/member-1/README.md)

</details>

<details>
<summary>Member 2 — Domain model and application architecture</summary>

**UML Class.** Domain classes, multiplicities, service data ownership and future product concepts.

![Member 2 UML Class diagram](docs/diagrams/member-2/images/smartlost-domain-classes.png)

**C4 Container.** Angular, Auth, Listings, Matching, their databases and private photo storage.

![Member 2 C4 Container diagram](docs/diagrams/member-2/images/smartlost-containers.png)

**Export note.** The class PNG predates the latest NMF extensions; its editable source includes source change sequences, current photo selection and embedding preparation tasks. The supplied container PNG shows the earlier model placement inside Matching. The current source separates the local AI runtime and external tunnel; Member 6 shows their deployment.

[Explanation and editable sources](docs/diagrams/member-2/README.md)

</details>

<details>
<summary>Member 3 — Authentication and sessions</summary>

**UML Sequence.** Refresh-token rotation, replay/concurrency rejection and planned current-session sign out.

![Member 3 UML Sequence diagram](docs/diagrams/member-3/images/smartlost-auth-sequence.png)

**C4 Component.** Authentication API, command pipeline, password/session/token services and the Auth-owned database.

![Member 3 C4 Component diagram](docs/diagrams/member-3/images/smartlost-auth-components.png)

**Export note.** The supplied sequence PNG begins at refresh and omits the initial sign-in interaction. The complete UC02 sign-in flow is available in the sequence source.

[Explanation and editable sources](docs/diagrams/member-3/README.md)

</details>

<details>
<summary>Member 4 — Listing publication and Listings Service</summary>

**UML Activity.** Draft creation, optional photo upload/analysis, manual fallback, validation and durable publication.

![Member 4 UML Activity diagram](docs/diagrams/member-4/images/smartlost-publication-activity.png)

**C4 Component.** Listings responsibilities for publication, photos, suggestions, recovery, credibility and synchronisation.

![Member 4 C4 Component diagram](docs/diagrams/member-4/images/smartlost-listings-components.png)

**Export note.** The supplied activity PNG groups analysis under Matching. The current activity source also shows inference on the local AI runtime through the authenticated tunnel.

[Explanation and editable sources](docs/diagrams/member-4/README.md)

</details>

<details>
<summary>Member 5 — Matching suggestions and Matching Service</summary>

**UML Sequence.** Suggestion requests, eligible candidate selection, cached visual evidence and relevance ranking.

![Member 5 UML Sequence diagram](docs/diagrams/member-5/images/smartlost-matching-sequence.png)

**C4 Component.** Suggestion coordination, selection, ranking, feature processing, photo access and Matching-owned persistence.

![Member 5 C4 Component diagram](docs/diagrams/member-5/images/smartlost-matching-components.png)

**Export note.** The supplied sequence PNG stops during ranking and omits the final eligibility checks/response. The component PNG predates the local inference client and tunnel. The current sources contain these details.

[Explanation and editable sources](docs/diagrams/member-5/README.md)

</details>

<details>
<summary>Member 6 — Azure delivery and hybrid deployment</summary>

**UML Deployment.** CI delivery, OIDC, Terraform state, registry, Key Vault, database bootstrap and private migration jobs.

![Member 6 UML Deployment diagram](docs/diagrams/member-6/images/smartlost-azure-deployment.png)

**C4 Deployment.** Browser, Azure apps/databases, scheduled jobs and local Qwen/DINOv3 inference through an external HTTPS relay.

![Member 6 C4 Deployment diagram](docs/diagrams/member-6/images/smartlost-hybrid-deployment.png)

**Export note.** These deployment diagrams describe the proposed environment. They do not certify provisioned Azure resources or an operational local HTTP wrapper.

[Explanation and editable sources](docs/diagrams/member-6/README.md)

</details>

## Services/modules

| Module | Responsibility | Documentation |
| --- | --- | --- |
| [`frontend/`](frontend/) | Angular report board, profile with paginated personal listings, sign-in, sign-out, registration and draft publication through Nginx | [Web guide](frontend/README.md), [communication](frontend/COMMUNICATION.md) |
| [`.github/`](.github/) | GitHub Actions workflows, PR/main validation, Coverlet gates, security and container checks | [CI guide](.github/README.md) |
| [`src/Services/Auth/SmartLost.AuthService.Api/`](src/Services/Auth/SmartLost.AuthService.Api/) | Register/login/refresh/confirm-email API, JWT issuance, rotating refresh sessions, safe confirmation page and an auth-only PostgreSQL database | [Module README](docs/AUTHSERVICE.md) |
| [`src/Services/Auth/SmartLost.AuthService.Worker/`](src/Services/Auth/SmartLost.AuthService.Worker/) | Auth Outbox worker with RabbitMQ profile publication (`Publish`), confirmation delivery over SMTP (`Email`), and an alternative bounded HTTP transport (`Batch`) | [Worker README](src/Services/Auth/SmartLost.AuthService.Worker/README.md) |
| [`src/Services/Listings/`](src/Services/Listings/) | Manually maintained Domain aggregates/entities with guarded listing, decision, recovery and credibility behavior; separate NMF/XMI models; EF migrations and atomic Outbox persistence; public GET categories/listings/details through CQRS | [Module README](src/Services/Listings/README.md), [API](src/Services/Listings/SmartLost.ListingsService.Api/README.md), [Application](src/Services/Listings/SmartLost.ListingsService.Application/README.md), [NMF model](src/Services/Listings/SmartLost.ListingsService.Modeling/README.md), [Domain and behavior](src/Services/Listings/SmartLost.ListingsService.Domain/README.md), [Infrastructure](src/Services/Listings/SmartLost.ListingsService.Infrastructure/README.md) |
| [`src/Services/Listings/SmartLost.ListingsService.Worker/`](src/Services/Listings/SmartLost.ListingsService.Worker/) | Inspect/Publish host for service-owned Outbox; Kubernetes uses persistent RabbitMQ publishing with confirms and retries | [Worker README](src/Services/Listings/SmartLost.ListingsService.Worker/README.md) |
| [`src/Services/Matching/`](src/Services/Matching/) | Suggestion ranking, automatic Lost–Found pairing, background embedding preparation, photo analysis, HTTP inference and profiling. Owns a PostgreSQL database and reads private photos through the Listings API. | [Module README](src/Services/Matching/README.md), [NMF model](src/Services/Matching/SmartLost.MatchingService.Modeling/README.md), [Communication](src/Services/Matching/COMMUNICATION.md), [Kubernetes](deploy/kubernetes/README.md#matching-api-and-postgresql) |
| [`SmartLost.BuildingBlocks.*`](src/BuildingBlocks/SmartLost.BuildingBlocks.Core/) | Reusable domain/event/result/pagination primitives, application behaviors, HTTP adapters and opt-in EF Core Outbox | [Building blocks guide](docs/BUILDING_BLOCKS.md) |
| [`AIModels/`](AIModels/) | Standalone `AIModels.slnx`; Qwen labels and DINO embeddings on CPU or NVIDIA CUDA, with an [authenticated laptop API](AIModels/SmartLost.Ai.Api/README.md) | [AI solution](AIModels/README.md), [Qwen guide](AIModels/Qwen3-VL-4B-Instruct-ONNX/README.md), [DINO guide](AIModels/DINOv3-ViTL16-ONNX/README.md) |

`SmartLost.AuthService.Api` owns its database. Listings owns a separate PostgreSQL database
through its Infrastructure context/migrations. Matching owns its separate `matchingservice` database. Cross-service identifiers
will be logical references, without foreign keys between service databases.

## Shared libraries/building blocks

| Project | Responsibility |
| --- | --- |
| [`SmartLost.Contracts.Listings`](src/Contracts/SmartLost.Contracts.Listings/README.md) | Stable `ListingType` contract (`Lost = 0`, `Found = 1`); used by both Listings and Matching runtime Domain models |
| `SmartLost.BuildingBlocks.Core` | Type-aware `Entity<TId>`, `AggregateRoot<TId>`, domain-event contracts, domain `Guard`, immutable `Result`/`Result<T>`, errors, explicit domain exceptions, `PageSlice<T>`/`PagedResult<T>` and pagination defaults; no framework dependencies |
| `SmartLost.BuildingBlocks.Application` | Sequential FluentValidation pipeline, reusable `BasePaginatedValidator<T>`/`IPaginatedRequest`, explicit domain-exception mapping, optional transaction/cache/authorization/profiling behaviors and shared profiling contexts, query cache metadata/contract, transaction/Outbox contracts, `EmailMessage`/`IEmailSender` contract and `ICurrentUser` |
| `SmartLost.BuildingBlocks.AspNetCore` | `ToActionResult`, HTTP `ProblemDetails`, sanitized unexpected-error handler, scoped HTTP current-user adapter and API registration |
| `SmartLost.BuildingBlocks.Infrastructure` | Generic EF unit-of-work/transaction adapters, optional OutboxDbContext with separate event coordinator; Redis-backed query cache with service/environment-scoped keys and a process-local store when Redis is unconfigured; `SmtpEmailOptions`/`SmtpEmailSender`; EF Outbox mapping/staging, leased delivery/retry/dead letters with `OutboxOptions.MessageTypes` filtering, and opt-in read-only inspection/continuous delivery hosts; each service owns its table and delivery adapter |
| [`SmartLost.BuildingBlocks.Messaging.RabbitMq`](src/BuildingBlocks/SmartLost.BuildingBlocks.Messaging.RabbitMq/README.md) | Opt-in persistent mandatory publishing, durable topic topology and publisher confirms, plus a manual-acknowledgement queue consumer; no database dependency |

The root, Listings and Matching solutions include the contracts project. Both runtime
Domain models use its ListingType. Generated NMF enums remain separate, with tests checking
their names and numeric values against the contract. No service calls or database migration
are added by sharing the enum.

See [dependencies, domain primitives, Outbox integration and transaction opt-in](docs/BUILDING_BLOCKS.md).
`AddBuildingBlocksApi()` also registers scoped `ICurrentUser` access to authenticated
user/token claims. Auth already calls this registration; register/login/refresh remain public,
while `/api/auth/me` validates the access JWT and dispatches an attribute-protected query.
See [current-user usage and claim mapping](docs/BUILDING_BLOCKS.md#current-user-identity).
Auth now uses the shared Outbox library: its EF context saves profile messages atomically
with business changes. The Kubernetes identity worker publishes these messages to RabbitMQ.
The alternative HTTP batch worker requires receiver routes and a service key. Unit tests cover
profile mapping, the HTTP publisher with a fake handler, bounded worker runs, domain guards
and current-user claims. PostgreSQL integration tests cover atomic Outbox rollback,
identity-version conflicts and competing delivery claims; CI coverage requirements remain unchanged.
AuthService enables the transaction behavior for register/login with ITransactionalCommand
and a scoped AuthUnitOfWork derived from shared EfUnitOfWork<AuthDbContext>. User/session/token/Outbox rows commit before a successful
response. Refresh keeps its own save/revocation flow so revocation persists even when
returning failure. Its user/session models use
`AggregateRoot<Guid>`, domain `Guard` checks and service-owned `AuthErrors`; token history
remains an entity. Event collections are ignored by EF; selected profile events are
persisted as Outbox messages, and local session events are cleared after commit. See
[Auth aggregate boundaries and event lifecycle](docs/AUTHSERVICE.md#domain-aggregates-guards-and-events).
[Build defaults](Directory.Build.props),
[build enforcement](Directory.Build.targets), [formatting/naming rules](.editorconfig) and
[NuGet configuration](NuGet.Config) provide the shared repository baseline.

## Local development and containers

Use the .NET SDK specified in [global.json](global.json). Rider, Visual Studio and VS Code
share the repository configuration. CI runs directly in GitHub Actions; no separate local
CI runtime or helper scripts are required.

For focused work, restore and build the selected solution from the repository root:

```sh
dotnet restore src/Services/Auth/Auth.slnx --locked-mode
dotnet build src/Services/Auth/Auth.slnx --no-restore --configuration Release --warnaserror
dotnet restore src/BuildingBlocks/BuildingBlocks.slnx --locked-mode
dotnet build src/BuildingBlocks/BuildingBlocks.slnx --no-restore --configuration Release --warnaserror
```

These commands build the included test projects without executing their tests.
The full-backend CI commands remain in [Quality and CI](#quality-and-ci).

The [local Qwen experiment](AIModels/Qwen3-VL-4B-Instruct-ONNX/README.md) uses ONNX Runtime GenAI
to load a local Qwen3-VL model on CPU or NVIDIA CUDA and extract English JSON object labels from an image using an
[editable prompt](AIModels/Qwen3-VL-4B-Instruct-ONNX/Prompts/image-labels.txt). It belongs to
[`AIModels.slnx`](AIModels/AIModels.slnx), with independent build configuration and commands.
Its source and configuration are versioned; model files and build outputs are ignored.
The AI solution is excluded from CI restore/build/format/test checks; repository-wide security scans still apply.
Follow the [macOS and Windows shared API key tutorial](AIModels/SmartLost.Ai.Api/README.md#shared-api-key-setup-on-macos-and-windows) to connect a new Matching device to the AI laptop and verify authentication through ngrok.

Both AI projects read model/resource paths and an explicit CPU/CUDA provider from their own ignored `appsettings.json`.
They use the standard .NET JSON configuration provider and a small path resolver.
Copy the adjacent `appsettings.example.json` and edit `Paths` before running them;
the [AI setup guide](AIModels/README.md#build-and-run) provides both copy commands
and path resolution rules. Local settings are copied into build/publish output;
`--model` remains an optional directory override.

The [DINOv3 application](AIModels/DINOv3-ViTL16-ONNX/README.md) in the same solution
loads the community ONNX export on CPU or NVIDIA CUDA and returns a normalized 1024-value image
embedding. It reads the downloaded preprocessing configuration and supports an
interactive image path or a `--model` override. Its Release build succeeded locally;
C# inference and revised float32 preprocessing passed the recorded tolerances
on 15 reference images. From `AIModels/`:

```sh
dotnet run --project DINOv3-ViTL16-ONNX/DinoVision.csproj --configuration Release -- "/absolute/path/to/image.jpg"
```

The DINO community download is pinned to revision
`9f74690bbbba9d76c4cce9062195fc7c95e23bb5`. Required files matched upstream
metadata and passed local checksums/ONNX structural validation on 2026-10-13.
The [model manifest](AIModels/DINOv3-ViTL16-ONNX/model-manifest.json) and
[checksum instructions](AIModels/DINOv3-ViTL16-ONNX/README.md#verify-a-downloaded-copy)
record that verification; it does not establish image-score quality or performance.
The [reference generation](AIModels/DINOv3-ViTL16-ONNX/Validation/README.md) also
completed Python CPU inference on 15 real JPEG/PNG images from `~/models/dataset`,
saving validated input/output arrays under ignored `artifacts/reference/`.
Generated AI validation reports and diagnostics stay in ignored `artifacts/`;
the Python tools enforce this location for output. Model manifests, configuration
examples and dependency locks remain tracked.
The run record pins image checksums and dependency versions. The
C# v2 comparison report under `artifacts/validation/dinov3-csharp-f32-v2-final-2026-10-13/`
records passed decoding/input/runtime/embedding checks with unchanged tolerances;
the failed v1 baseline is retained. Nine local
[preprocessing regression tests](AIModels/DINOv3-ViTL16-ONNX.Tests/README.md) passed.
The local Python validation tools disable ONNX telemetry before initialization;
three full reruns exited normally after a reported intermittent native shutdown abort.
Its exact cause remains unconfirmed; see the
[validation guide](AIModels/DINOv3-ViTL16-ONNX/Validation/README.md#native-shutdown-abort-investigation).
Matching-quality evaluation remains pending.
The latest v3 report also passed 15/15 images; its saved arrays and file identities
were checked. See the [validation guide](AIModels/DINOv3-ViTL16-ONNX/Validation/README.md)
for reference/comparison commands, tolerances, artifact locations and seven Python
checks. Use the DINO `--diagnostics` option to capture binary stages for a single image.
The validation environment pins Transformers 5.25.0 to address CVE-2026-145808.
The [DINO validation guide](AIModels/DINOv3-ViTL16-ONNX/Validation/README.md#environment)
lists the synchronized pins, installation commands and earlier comparison results.

Docker-related configuration includes [`.dockerignore`](.dockerignore),
[`docker-compose.yml`](docker-compose.yml) and
[`src/Services/Auth/SmartLost.AuthService.Api/Dockerfile`](src/Services/Auth/SmartLost.AuthService.Api/Dockerfile),
[the Auth worker Dockerfile](src/Services/Auth/SmartLost.AuthService.Worker/Dockerfile) and
[`src/Services/Matching/SmartLost.MatchingService.Api/Dockerfile`](src/Services/Matching/SmartLost.MatchingService.Api/Dockerfile).
The default `aset-master-year-1` stack has Auth, Listings and Matching: three API
containers, each with its own PostgreSQL container, image and data volume, plus
`mailpit` (`axllent/mailpit:v1.34.0`) for local SMTP email capture (`127.0.0.1:1025` SMTP
and `http://localhost:8025` Web UI) and `auth-email-worker` (`Worker:Mode=Email`,
polling every 2s for `auth.email.confirmation_requested` after registration commits).
An internal Redis container provides the Listings and Matching query cache.
The optional `workers` profile adds the finite `Batch` Auth Outbox job (`auth-outbox-worker`)
without an exposed port. Matching setup, migration and test-flow commands are in the
[Matching README](src/Services/Matching/README.md#local-development); copy its two
`appsettings*.example.json` files before starting `matching-service`. The Matching
Dockerfile's default `runtime` target is the Compose image; its opt-in `migrations`
target builds an EF bundle used only by the local Kubernetes Job.
`auth-db` and `listings-db` use `postgres:16-alpine`. `matching-db` uses the digest-pinned
`pgvector/pgvector:0.8.7-pg16-trixie` image (PostgreSQL 16.16 with pgvector 0.8.7), and
Kubernetes uses the same pin. An existing `matching-db-data` volume is reused; apply the
Matching migrations before starting `matching-service` (see [Database and migrations](#database-and-migrations)).
Listings uses its own [API Dockerfile](src/Services/Listings/SmartLost.ListingsService.Api/Dockerfile)
and the same root Compose file. There is no separate Listings Compose stack.
The API image uses locked restore and excludes local settings from its build context.
The .NET runtime images run `apt-get upgrade` to apply Ubuntu security fixes published
after the pinned base image. The shared ASP.NET `10.0.16` runtime digest includes the patched Ubuntu `login`
and `passwd` packages. The [RabbitMQ Dockerfile](deploy/kubernetes/images/rabbitmq/Dockerfile)
checks the patched Ubuntu `login.defs` and `passwd` versions at build time.
[USN-9867-1](https://ubuntu.com/security/notices/USN-9867-1)
The CI Trivy image gate fails on HIGH/CRITICAL findings.
The standalone `AIModels/` folder is also excluded from the AuthService image build context.
Compose mounts the ignored Docker settings file read-only at runtime.

Auth and Listings runtime Dockerfiles patch inherited Ubuntu APT and GNU C Library
packages. They use HTTPS package sources, require APT packages at least
`2.8.4ubuntu0.1` and GNU C Library packages at least `2.39-0ubuntu8.13`, clear
package lists, and then run the application as a non-root user.
[APT advisory](https://ubuntu.com/security/notices/USN-8996-1) · [GNU C Library advisory](https://ubuntu.com/security/notices/USN-9730-1)
If the fixed packages are unavailable, image build fails. Existing Trivy HIGH/CRITICAL
and secret-scan failure gates remain enabled; updating NuGet packages alone cannot fix
an inherited operating-system package.
Both Auth (`SmartLost.AuthService.Api/Dockerfile`, `SmartLost.AuthService.Worker/Dockerfile`)
and Listings pin their `10.0.401` SDK and ASP.NET `10.0.16` runtime digests, run as the
built-in non-root `app` user (UID/GID `1654`), and expose an opt-in EF `migrations`
bundle target for Kubernetes migration Jobs, including the patched .NET runtime for
[GHSA-p3jp-9v83-76w9](https://github.com/dotnet/runtime/security/advisories/GHSA-p3jp-9v83-76w9).
Local Linux/arm64 verification on 2026-11-06 rebuilt earlier images and passed Trivy 0.74.0;
on 2026-11-20, after moving confirmation email delivery into `OutboxMessages` /
`auth-outbox-worker` (`Worker:Mode=Email`) and updating `GET /api/auth/confirm-email` to
render the safe HTML form, Docker Desktop rebuilt all three Auth targets (`smartlost-auth-api:local`,
`smartlost-auth-migrations:local` and `smartlost-auth-worker:local`) and passed Trivy 0.74.0
(`fs` + `image vuln,secret`), Gitleaks v8.30.1 (`git` 98 commits + clean `HEAD` export),
all 399 unit tests / Coverlet gates (96.37% overall, 99.24% changed lines vs branch base),
all 28 integration tests (`Auth` 19/19, `Listings` 7/7, `Matching` 2/2) and live Kind
`v0.33.0` (`v1.37.0`) E2E checks (`auth-service` 3/3 + `auth-outbox-worker` 1/1 delivering
via Mailpit on `http://localhost:5080`). Hosted GitHub Actions CI remains separate.

Copy the JSON setup templates from the repository root:

```sh
cp -n .env.example .env
cp -n src/Services/Auth/SmartLost.AuthService.Api/appsettings.example.json src/Services/Auth/SmartLost.AuthService.Api/appsettings.json
cp -n src/Services/Auth/SmartLost.AuthService.Api/appsettings.Docker.example.json src/Services/Auth/SmartLost.AuthService.Api/appsettings.Docker.json
cp -n src/Services/Matching/SmartLost.MatchingService.Api/appsettings.example.json src/Services/Matching/SmartLost.MatchingService.Api/appsettings.json
cp -n src/Services/Matching/SmartLost.MatchingService.Api/appsettings.Docker.example.json src/Services/Matching/SmartLost.MatchingService.Api/appsettings.Docker.json
cp -n src/Services/Listings/SmartLost.ListingsService.Api/appsettings.example.json src/Services/Listings/SmartLost.ListingsService.Api/appsettings.json
cp -n src/Services/Listings/SmartLost.ListingsService.Api/appsettings.Docker.example.json src/Services/Listings/SmartLost.ListingsService.Api/appsettings.Docker.json
```

Each service uses appsettings.json for local API/EF commands (`Host=localhost`) and
appsettings.Docker.json for its container (`Host=auth-db`, `listings-db` or `matching-db`).
Set LISTINGS_POSTGRES_PASSWORD in the root `.env` and use the same password in Listings
JSON connection strings. Also replace the `REDIS_PASSWORD` placeholder in `.env`. Compose
passes it to Redis and builds `ConnectionStrings__Redis` for `listings-service` and
`matching-service` from it. `docker compose config` fails until both variables are set. Compose loads the root `.env` automatically. PowerShell uses the same paths with `Copy-Item` instead of `cp`.
Local `appsettings*.json` files are ignored by Git; only `appsettings*.example.json` files
are versioned. Replace the JWT signing-key placeholder in local files. For Auth, generate a separate
32-byte key once with `openssl rand -base64 32` and set `EmailConfirmation:EncryptionKey`
in the ignored Auth settings. Compose shares the Docker setting with the email worker.
Native worker processes must use the same key as the API. The worker builds the email
from the recipient, encrypted token and expiration stored in the Outbox. Compose's database
uses the documented development-only password in the examples; keep database passwords
consistent if changing the local stack. Share completed JSON settings privately with teammates.
.NET loads configuration directly from JSON; no extra file loader or user-secrets setup is required.
Before starting Matching in Compose or with `dotnet run`, set `AiRuntime:BaseUrl` and
`AiRuntime:ApiKey` in its ignored settings. See the [laptop API setup](AIModels/SmartLost.Ai.Api/README.md#shared-api-key-setup-on-macos-and-windows).

Validate and start the stack:

```sh
docker compose config --quiet
docker compose up -d --wait auth-db listings-db matching-db
```

Apply each service's [database migrations](#database-and-migrations) before starting
the APIs, then start the complete stack:

```sh
docker compose up -d --build
```

Stop the stack:

```sh
docker compose stop
```

Remove the stack:

```sh
docker compose down
```

Remove the stack and its managed volumes **including their local database data**:

```sh
docker compose down -v
```

`stop` preserves containers and data; `down` removes containers/network but preserves the
Compose-managed database volumes. An adopted external Listings volume is retained even
with `down -v`; deleting it requires a separate explicit Docker volume removal. Compose binds
published ports to the host's IPv4 loopback address `127.0.0.1`. Auth is
`http://localhost:8080` (DB `localhost:5432`, Mailpit SMTP `127.0.0.1:1025` and
Web UI `http://localhost:8025`), Listings is `http://localhost:5081` (DB `localhost:5433`)
and Matching is `http://localhost:8081` (DB `localhost:5434`).
Local `dotnet run` still uses the launch profile ports in
[`src/Services/Auth/SmartLost.AuthService.Api/Properties/launchSettings.json`](src/Services/Auth/SmartLost.AuthService.Api/Properties/launchSettings.json).

For the optional worker, copy the adjacent `outboxsettings*.example.json` templates and
configure real receiver routes and a service key as described in the
[Worker README](src/Services/Auth/SmartLost.AuthService.Worker/README.md). Local files are
ignored by Git and excluded from image/publish output. After applying Auth migrations:

```sh
docker compose --profile workers config --quiet
docker compose --profile workers run --build --rm auth-outbox-worker
```

This performs a bounded run and exits. Repeat it or schedule it externally; an Azure
schedule has not been deployed. Stop/remove optional-profile containers with
`docker compose --profile workers stop` / `docker compose --profile workers down`.
Volume removal remains destructive.


Listings is part of the root Compose stack. Its API reads the ignored
`src/Services/Listings/SmartLost.ListingsService.Api/appsettings.Docker.json` through a
read-only `/app/appsettings.json` bind, like Auth and Matching. Its PostgreSQL password
comes from the root `.env`; the API password must match. JSON is excluded from image
and publish output. Host port 5081 remains loopback-only; stop any local API using it.

For only Listings, after configuring settings and applying migrations:

```sh
docker compose up -d --build listings-service
docker compose logs --tail 100 listings-service
docker compose stop listings-service listings-db
```

For an existing standalone Listings database, retain its volume before removing the old
stack without `-v`. Set `LISTINGS_POSTGRES_VOLUME` to its actual Docker volume name and
`LISTINGS_POSTGRES_VOLUME_EXTERNAL=true` in the root `.env`. The current local setup
adopts `listings_listings-db-data` directly; no data copy or schema reset is needed.
Fresh setups leave both optional variables unset so Compose creates its own named volume.
An adopted external volume is never deleted by `docker compose down -v`.

Seed an already-migrated Listings database without another HTTP listener:

```sh
docker compose run --rm --no-deps listings-service --SeedData:Only=true
```

Container startup never applies migrations. See [Listings setup and lifecycle](src/Services/Listings/SmartLost.ListingsService.Api/README.md#docker-api-and-database).


The Listings API and EF CLI now share the ignored local connection file at
`src/Services/Listings/SmartLost.ListingsService.Api/appsettings.json` (Infrastructure links
it into design-time output). After applying the migration, run the public read API:

```sh
dotnet run --project src/Services/Listings/SmartLost.ListingsService.Api --launch-profile http
```

It listens on **http://localhost:5081**; Development-only Swagger UI is at
`/swagger/index.html` and OpenAPI at `/openapi/v1.json`. The local launch profile requests
opening Swagger in a browser. Seed the migrated database without starting HTTP:

```sh
sh src/Services/Listings/seed.sh
```

The script runs the API project's Development-only seed command and exits. Alternatively,
opt into fixtures during API startup with `-- --SeedData:Enabled=true`. The seeder reuses three
categories and six listings on sequential runs, including hidden Draft/Closed examples;
it is off by default, Development-only and never applies migrations. See the
[API setup and seed guide](src/Services/Listings/SmartLost.ListingsService.Api/README.md).

### Local Kubernetes for Auth, Listings and Matching

The [web Dockerfile](frontend/Dockerfile) builds Angular with Node and serves it with Nginx. Its Alpine runtime applies package updates with `apk upgrade --no-cache`. The `smartlost-web` ClusterIP Service is accessible at [localhost:4200](http://localhost:4200) while the web port-forward runs.

Use the [local helper](k8s.sh) to avoid repeating Docker/Kind/kubectl commands. For first
setup, run `./k8s.sh config` and edit the ignored credential files under
`deploy/kubernetes/local`. In `deploy/kubernetes/local/matching-ai/.env`, set `base-url`
to the laptop API's HTTPS origin and `api-key` to its shared key. `up` and Matching
deployments validate both before starting cluster work. [Matching AI setup](deploy/kubernetes/README.md#matching-ai-configuration)

```sh
./k8s.sh help
./k8s.sh up               # First setup/resume: build/load all, infra, migrate, start
./k8s.sh deploy web       # Rebuild and roll out Angular/Nginx only
./k8s.sh ui web           # Open localhost:4200 while this command runs
./k8s.sh deploy auth      # Update Auth API + migration bundle + Mailpit
./k8s.sh deploy listings  # Update Listings API + worker + migration bundle
./k8s.sh migrate auth     # Rebuild/load/apply Auth migrations (or: listings / all)
./k8s.sh ui mailpit       # Port-forward Mailpit UI to http://localhost:8025
./k8s.sh deploy matching  # Update Matching database schema and API
./k8s.sh ui matching      # Matching Swagger on localhost:5083
./k8s.sh deploy monitoring # Provision opt-in Prometheus, Grafana, and kube-state-metrics
./k8s.sh ui grafana       # SmartLost Monitoring at localhost:3000
./k8s.sh status
./k8s.sh stop             # Retain all database/broker PVCs; no volume deletion
```

Build, migration, log and UI commands are documented in the
[runbook](deploy/kubernetes/README.md#short-local-commands). The helper uses only
the explicit local Kind context; it is not invoked by CI or a deployment workflow.

The [monitoring runbook](deploy/kubernetes/monitoring/README.md) covers API, database,
Kubernetes, RabbitMQ and AI metrics, the Listings publication monitor, and the Bombardier demo.
Run `./deploy/kubernetes/monitoring/stress-test.sh all` for the local demo or pass
`reads`, `publication`, `violation`, or `ai` to show one test.

A successful `up` or application deployment ends with a local Kind image cleanup. It removes older unused
imports and preserves tagged images, images referenced by workloads or containers, and persistent
volumes. [Cleanup policy and requirements](deploy/kubernetes/README.md#automatic-kind-image-cleanup)

The [Kubernetes runbook](deploy/kubernetes/README.md) runs three Auth API replicas,
two Auth workers from one image (`auth-outbox-worker` for SMTP and `auth-identity-worker` for RabbitMQ),
PostgreSQL 16 and Mailpit (`v1.34.0`), plus three Listings API replicas, one Outbox Publish
worker, PostgreSQL 16 and RabbitMQ 4.4. Each database and RabbitMQ StatefulSet has its own
1 GiB PVC; Mailpit runs in-memory with a read-only rootfs and non-root UID/GID `65532`.
ConfigMaps/Secrets supply configuration (including `auth-settings` with `mailpit:1025`,
`http://localhost:4200/api/auth/confirm-email` and `Worker:Mode=Email`, plus `auth-credentials`
with `Jwt__SigningKey` and the separate `auth-email-protection` Secret for API and email worker);
explicit `auth-migrate` and `listings-migrate` EF bundle Jobs run before the applications.
Both Auth and Listings API/worker Dockerfiles build separate images (`runtime` and opt-in
`migrations` targets) alongside the [patched broker Dockerfile](deploy/kubernetes/images/rabbitmq/Dockerfile).
The broker image runs RabbitMQ directly, patches APT and GNU C Library, and removes the
unused Pebble executable affected by CVE-2026-97054.

Matching runs [two API pods and its own PostgreSQL StatefulSet](deploy/kubernetes/README.md#matching-api-and-postgresql)
in the same `smartlost-local` cluster and `smartlost` namespace. The API has an internal
ClusterIP Service (port 80 to container port 8080). PostgreSQL is internal at
`matching-db:5432`, with PVC `database-data-matching-db-0`, and runs the same pinned pgvector
image as Compose under UID/GID 70, so PVCs created by the former Alpine image stay readable.
A `matching-migrate` Job must succeed before the API rolls out. The local overlay enables
`Development` for Swagger and the test endpoints. Matching uses the real laptop API with
the URL and key from Secret `matching-ai-runtime`. Readiness uses `/health/ready` and liveness uses
`/health/live`. Swagger and the Development-only routes are reached through the
port-forward at `http://localhost:5083/swagger`, so Kind port mappings are unchanged. The
photo-analysis cache uses the shared Redis. If Redis readiness times out, the local deploy
helper warns and continues. Both APIs can serve queries while the cache is unavailable. Matching's demo seed deletes all Matching
rows; use it only on a disposable Kubernetes database.

Auth is exposed at `http://localhost:5080/swagger` (NodePort `30080`) and Listings at
`http://localhost:5082/swagger` (NodePort `30081`) through the Kind port mappings. PostgreSQL,
Mailpit (`1025` SMTP / `8025` UI) and RabbitMQ remain internal; Mailpit and RabbitMQ UI
access use optional `./k8s.sh ui` port-forwards. Root Compose remains independent and starts
neither RabbitMQ nor Kubernetes Jobs. Azure deployment remains inactive.

Auth publishes `auth.user.created` and `auth.user.identity_changed` to the shared
`smartlost.events` exchange with exact bindings to `smartlost.auth.identity`. Confirmation
requests go directly from the email worker to Mailpit.

The Listings worker polls due Outbox rows in bounded batches, publishes persistent mandatory
messages to topic exchange `smartlost.events`, and marks them processed only after broker confirms.
Decision notifications go to `smartlost.listings.notifications`. Every change sequence of a
published listing produces a version-1 [`ListingSearchSnapshot`](src/Contracts/SmartLost.Contracts.Listings/ListingSearchSnapshot.cs)
(`listings.listing.search-snapshot`), staged in the same transaction as the change and routed to
`smartlost.matching.listing-snapshots`. Matching consumes that queue and draft-analysis requests
from their own queues. It applies a snapshot only when its `ChangeSequence` is newer and
acknowledges after the projection commits, so duplicates and late or backfilled snapshots cannot
reopen a withdrawn listing. Failures use existing retry/lease/dead-letter fields. `ProcessedOn`
means broker acceptance. Local worker startup defaults to read-only Inspect; the finite Backfill
mode stages snapshots for listings published earlier. See
[settings/modes and backfill](src/Services/Listings/SmartLost.ListingsService.Worker/README.md).

## Database and migrations

`SmartLost.AuthService.Api` owns the `authservice` PostgreSQL database. The service uses EF Core with a
dedicated connection string named `AuthDatabase`. Its [Infrastructure migrations](src/Services/Auth/SmartLost.AuthService.Infrastructure/Persistence/Migrations/)
contain `InitialCreate`, which creates `Users` and the unique normalized-identity indexes,
`AddRefreshTokens`, which creates per-login sessions and hashed refresh-token history,
`AddAuthOutbox`, which adds `OutboxMessages` and the user identity-version column, and
`AddEmailConfirmation`, which adds `Users.EmailConfirmed`/`EmailConfirmedAtUtc` and
`EmailConfirmationTokens` (hashed single-use tokens with expiry).
Apply the latest migration before starting either updated Auth process.
The entity mappings live in [UserAccountConfiguration](src/Services/Auth/SmartLost.AuthService.Infrastructure/Persistence/Configurations/UserAccountConfiguration.cs)
and [EmailConfirmationTokenConfiguration](src/Services/Auth/SmartLost.AuthService.Infrastructure/Persistence/Configurations/EmailConfirmationTokenConfiguration.cs);
`AuthDbContext` applies service entity configurations and the shared Outbox mapping.
The Auth API and its workers share the Auth-owned database.
Migrations are applied explicitly through `dotnet ef database update` before starting the
API, including with Compose. API startup does not create or migrate the schema in any environment.
Each future service must own its context, migrations and database; there are no cross-service
foreign keys or shared service migrations.

Restore the repository's pinned EF Core 10.0.12 tool and inspect migrations without a database:

```sh
dotnet tool restore
dotnet ef migrations list --no-connect --project src/Services/Auth/SmartLost.AuthService.Infrastructure --startup-project src/Services/Auth/SmartLost.AuthService.Infrastructure --context AuthDbContext
dotnet ef migrations has-pending-model-changes --project src/Services/Auth/SmartLost.AuthService.Infrastructure --startup-project src/Services/Auth/SmartLost.AuthService.Infrastructure --context AuthDbContext
```

The [AuthService database guide](docs/AUTHSERVICE.md#database-and-migrations) contains
connection setup, migration creation/application and SQL generation commands. Design-time
commands use the Infrastructure factory without running API startup. Local migration
application is explicit. The gated [Azure staging workflow](docs/DEPLOYMENT.md)
runs the private migration jobs before rolling out service images.

The checked-in EF migrations are the source of truth. See
[manual application commands](docs/AUTHSERVICE.md#apply-the-refresh-token-migration-yourself).
Generate SQL on demand for review; SQL exports do not need to be committed.

Listings owns `listingsservice` with connection key `ListingsDatabase`. Its
[Infrastructure](src/Services/Listings/SmartLost.ListingsService.Infrastructure/README.md)
contains ListingsDbContext, seven domain configurations plus the shared Outbox mapping,
a design-time factory, InitialCreate and AddListingsOutbox.
The schema stores listings, photos, categories/assignments, decisions, recoveries and
credibility entries. Auth identities are GUID references with no cross-database FKs.
Apply the existing migration explicitly after configuring the local database:

```sh
dotnet ef database update --project src/Services/Listings/SmartLost.ListingsService.Infrastructure --startup-project src/Services/Listings/SmartLost.ListingsService.Infrastructure --context ListingsDbContext
```

Infrastructure is also the CLI startup project; migrations do not start the Listings API.
The [module guide](src/Services/Listings/SmartLost.ListingsService.Infrastructure/README.md#ef-cli)
has offline inspection, new migration and SQL generation commands. Selected local domain
notifications are staged through the shared OutboxDbContext atomically with business saves;
event collections are ignored as EF columns. The seed uses the shared EF unit of work.
AddListingsOutbox adds the Outbox table. AddListingMatchingAvailability adds
`Listings.MatchingAvailability` and derives Reserved/Consumed from existing Accepted/Confirmed
decisions with hand-written SQL in the migration. Migrations do not backfill historical
messages; run the worker's Backfill mode once after deploying this change. The worker supports
Inspect, broker-confirmed RabbitMQ Publish and Backfill modes. AddSuggestionDismissals creates
owner-scoped photo review records. Listings commits draft publication, decisions and recovery
through its transactional commands.

`SmartLost.MatchingService.Api` owns the separate `matchingservice` PostgreSQL database
(connection string `MatchingDatabase`). It is reachable only from Matching. Its
[checked-in migrations](src/Services/Matching/SmartLost.MatchingService.Infrastructure/Persistence/Migrations/)
include `InitialCreate`, `AddDraftPhotoAnalyses`, `EnablePgvector`,
`AddPublicationEmbeddingWork`, `AddPhotoFocus`, `TrackFocusCapacityResponses`, and
`CanonicalPhotoCategories`, `ListingTextRetrieval`, `SparseTextRetrieval` and `AutomaticSuggestions`.
The matching data includes:
- `SearchListings`
- `LexicalDocuments`, `LexicalPostings`, `LexicalDocumentFrequency` and `LexicalCorpus` for TF-IDF
- `ImageEmbeddings`, with a `real[]` vector column
- `EmbeddingPreparationTasks`
- `PhotoFocusJobs`
- `PhotoFocusSelections`
- `PhotoAnalyses`
- `AutomaticSuggestionWork`, `AutomaticSuggestionPairs` and `AutomaticSuggestionVersions`

They also create the unique photo/model target indexes. `EnablePgvector` runs
`CREATE EXTENSION IF NOT EXISTS vector` and leaves `ImageEmbeddings.Vector` as `real[]`.
Vector queries cast it with `"Vector"::vector`, so stored DINOv3 embeddings stay usable
without re-uploading photos or rerunning inference. The migration also rebuilds the Matching
indexes, because text indexes written by the former Alpine (musl) image are misordered under
the Debian (glibc) image. `CREATE EXTENSION vector` needs a superuser; the local Compose and
Kubernetes `matchingservice` user is one. Only Matching's database has pgvector. Listing IDs
are logical references; there are no foreign keys to Listings or Auth. The reused-volume test
verifies that the applied migration history matches the migrations registered by EF.
Apply the migrations explicitly after starting `matching-db` and before starting the API:

```sh
dotnet ef database update --project src/Services/Matching/SmartLost.MatchingService.Infrastructure --startup-project src/Services/Matching/SmartLost.MatchingService.Infrastructure --context MatchingDbContext
```

In local Kubernetes, Matching owns a separate `matchingservice` database in the
`matching-db` StatefulSet. It is not the Compose volume. `./k8s.sh migrate matching` applies the
same checked-in migrations through the `matching-migrate` bundle Job; `./k8s.sh deploy matching`
runs that Job before rolling out the API.

See [Matching tables and migration commands](src/Services/Matching/README.md#data-and-integration-ownership).

## API surface

`SmartLost.AuthService.Api` exposes these endpoints:

| Method | Route | Description |
| --- | --- | --- |
| `POST` | `/api/auth/register` | Creates an account, queues a confirmation email in `OutboxMessages` and starts a session |
| `POST` | `/api/auth/login` | Authenticates by email and password and creates a token session |
| `POST` | `/api/auth/logout` | Revokes the session identified by the refresh token. Browser mode expires both cookies. Returns 204. |
| `POST` | `/api/auth/refresh` | Rotates the access and refresh credentials for a session, including when Angular restores it after reload |
| `GET` | `/api/auth/confirm-email?token=...` | Renders a safe HTML confirmation page whose button submits `POST /api/auth/confirm-email` (never consumes the token on `GET`) |
| `POST` | `/api/auth/confirm-email` | Confirms an email address from a `{ "token": "..." }` JSON payload and consumes the single-use token |
| `GET` | `/api/auth/me` | Returns the authenticated profile and current email confirmation status |
| `POST` | `/api/auth/me/verification-email` | Requests a confirmation link for the authenticated account. Repeats within one minute reuse the recent email. |
| `GET` | `/api/auth/authors/{id}` | Returns the public username and email confirmation flag for a report byline |

Login accepts `{ "email": "user@example.com", "password": "your-password" }`.
Email matching trims whitespace and ignores casing.
Registration requires unique usernames and emails after trimming and case normalization.
Duplicates return HTTP 409, including database conflicts during concurrent registrations.

In Development, Swagger UI is available at `/swagger` and uses the OpenAPI document at
`/openapi/v1.json`. Open `http://localhost:8080/swagger` with Compose, `http://localhost:5080/swagger`
with local Kubernetes (`./k8s.sh up`), or `http://localhost:5048/swagger` with the local HTTP launch
profile to test endpoints using **Try it out**. Both documentation routes are disabled outside Development.
Register, login and refresh issue access and refresh credentials. Angular receives both in
`HttpOnly` cookies and restores the session on reload. API clients use the JSON token response
and bearer authentication. [Browser auth contract](docs/AUTHSERVICE.md#browser-sessions)
`GET /api/auth/confirm-email?token=...` returns an HTML confirmation page (`200` with
confirm button or `400` without button if `token` is blank) with `Referrer-Policy`,
`X-Frame-Options`, `nosniff` and `Content-Security-Policy` headers so email link scanners
never consume the token. Submitting the form sends `POST /api/auth/confirm-email`, returning
200 with `EmailConfirmationResponse` (`userId`, `email`, `emailConfirmed`, `confirmedAtUtc`),
400 for missing/invalid/expired tokens, and 409 when a confirmation token has already been consumed.
(No email-change endpoint exists yet; future email-change support should invalidate prior tokens.)
Refresh accepts the browser refresh cookie or the API client's `{ "refreshToken": "the-latest-issued-token" }` payload.
Refresh sessions expire after seven days by default (`Jwt:RefreshTokenExpiryDays`, range 1–90);
rotation preserves that absolute expiry. Reusing an old token revokes its whole session.
Expiry values use PostgreSQL's microsecond precision consistently in responses and storage.
See [refresh token behavior and migration scripts](docs/AUTHSERVICE.md#refresh-tokens).
Refresh-token tests use isolated SQLite databases for rotation, expiry, replay and competing
updates; they do not apply migrations to the local PostgreSQL database.
Application failures use `application/problem+json` with an error code, trace identifier and
field errors when applicable (400 validation, 409 duplicate account or consumed confirmation
token, 401 invalid credentials). Malformed request bodies use ASP.NET validation problems.
Unexpected exceptions return a sanitized 500 problem and are logged server-side.


Listings exposes public report reads, private draft management and suggestions for owners of Lost reports.

| Method | Route | Description |
| --- | --- | --- |
| POST | `/api/listings/drafts` | The web editor automatically requests traits and an embedding after creation, shows the uploaded photo, allows editing and saving during analysis, and enables publication once both results are ready or an AI error or timeout occurs. Requires owner authentication and multipart `type` + `photo`. Creates a private draft and returns its listing and photo references. [Swagger steps](src/Services/Listings/SmartLost.ListingsService.Api/README.md#upload-a-draft-from-swagger) |
| POST | `/api/listings/drafts/{listingId}/traits` or `/embedding` under the same draft | Owner requests Qwen traits or a DINO embedding for the current photo. Returns 202. |
| GET | `/api/listings/drafts/{listingId}/analysis` | Owner reads per-operation status, suggestions and embedding metadata. [Test from Swagger](src/Services/Listings/SmartLost.ListingsService.Api/README.md#analyze-the-uploaded-draft) |
| GET | `/api/categories` | Active category IDs, normalized names and optional broad classes, ordered by name |
| GET | `/api/listings/mine` | Lists the JWT owner’s reports across all states. Optional `state`, `type`, `closureReason`, `pageIndex` and `pageSize`. |
| GET | `/api/listings` | Open listings with optional authorId (public profile), type, category and radius filters (latitude, longitude and radiusMeters together), and zero-based pagination |
| GET | `/api/listings/{id}/photo` | Public JPEG or PNG of an Open report, re-encoded at full upright resolution without uploaded metadata such as EXIF/GPS. Use `?preview=true` for a JPEG thumbnail with a maximum edge of 480 pixels. |
| GET | `/api/listings/drafts/{id}/photo` | Returns the uploaded image to the draft owner. |
| DELETE | `/api/listings/drafts/{id}` | Deletes an owned draft and its uploaded photo. Returns 204. |
| GET / PATCH | `/api/listings/drafts/{id}` | Owner reads or partially edits a private draft, including confirmed traits and categories. |
| POST | `/api/listings/drafts/{id}/publish` | Owner publishes the reviewed revision and creates or reuses its category atomically. [Category review in pgAdmin](src/Services/Listings/SmartLost.ListingsService.Infrastructure/README.md#category-review) |
| PUT | `/api/listings/{id}` | Owner updates an Open report at its current revision. Changed details invalidate unconfirmed matches. |
| POST | `/api/listings/{id}/withdraw` | Owner closes an Open listing without a recovery award. |
| GET | `/api/listings/{id}/match-decisions` | Owner-only match requests and outcomes for an owned Lost or Found report. |
| POST | `/api/listings/{lostId}/match-decisions` | Lost owner requests a match with a Found report at the reviewed revisions. |
| POST | `/api/match-decisions/{id}/approve` or `/reject` | Found owner responds to the request. Approval reserves both reports. |
| POST | `/api/match-decisions/{id}/cancel-acceptance` or `/confirm-recovery` | Lost owner cancels the request or confirms recovery after approval and handover. [Swagger walkthrough](src/Services/Listings/SmartLost.ListingsService.Api/README.md#publish-and-recover-from-swagger) |
| GET, POST | `/api/match-decisions/{id}/messages` | Read or send private handover messages while the finder-approved match is active. Only the two owners have access. |
| GET | `/api/listings/{id}/suggestions` | Loads up to 3 ranked Found results and a resumable cursor for an owned Open Lost report. Angular loads the first results on opening the report and appends subsequent results with **Load more**. Uses the shared per-owner `listing-suggestions` policy. |
| GET | `/api/listings/{id}/suggestions/updates` | Lost owner's version check for automatic suggestions. Returns `{ "version": "0" }` before the current projection has a stored update. Uses a separate `listing-suggestion-updates` policy. |
| PUT | `/api/listings/{id}/suggestions/{candidateId}/dismissal` | Lost owner's idempotent “Not my item” action for the displayed photo pair |
| GET | `/api/listings/{id}/suggestions/{candidateId}/thumbnail` | Lost owner's thumbnail read for a current, visible Found photo revision |
| GET | `/api/listings/{id}/focus/{photoId}/{revision}` or `/photo` under the same route | Owner's focus status or upright original preview |
| POST / PUT | `/proposals` or `/selection` under the same focus route | Request localization or explicitly confirm a crop |
| GET | `/api/listings/{id:guid}` | Open listing details, author ID and safe optional photo metadata; hidden/missing records return 404 |

`pageIndex` defaults to 0 and `pageSize` to 10 (1..100); optional `type=Lost`/`Found`
and `categoryId=<guid>` combine with AND. Validation failures return 400. The list and detail JSON contain photo metadata. Image bytes are available from the separate photo route. Public GETs require no JWT. Matching can read an exact uploaded revision through a separate internal listener. GET /api/categories
uses a 300-second MediatR cache in Redis (Compose/Kind), shared by all replicas; failures/cancellation are not stored. Development-only OpenAPI/Swagger and
[full HTTP examples](src/Services/Listings/SmartLost.ListingsService.Api/README.md) are documented separately.

`SmartLost.MatchingService.Api` exposes **development-only test endpoints**. They return 404 outside
Development and have no service authentication. They are not the final Listings-to-Matching contract:

| Method | Route | Description |
| --- | --- | --- |
| `POST` | `/api/matching/demo/seed` | Deletes all Matching rows and seeds the fixed demo scenario |
| `POST` | `/api/matching/demo/listings/{listingId}/embedding/process` | Processes the embedding task of a listing's current photo |
| `POST` | `/api/matching/embedding-tasks/{taskId}/process` | Processes one embedding preparation task |
| `POST` | `/api/matching/suggestions` | Development hybrid-ranked suggestion pool or Pending/Unavailable status |
| `POST` | `/api/matching/photo-analysis` | Qwen labels for a mounted test photo through the configured AI runtime |
| `GET` | `/api/matching/demo/logs?count=10` | Last Matching log entries (in-memory, newest first) |

Trusted services can call `GET /internal/matching/listings/{listingId}/visual-suggestions`
with `X-Listings-Photo-Key` and an expected source revision. It returns a paginated pgvector
ranking with similarity scores and listing/photo revisions. Listings calls it for the
Lost owner's suggestions feed and rechecks the ranked results against its own database.
The Found incident date may be up to 30 calendar days before the Lost incident date, inclusive.
Matching selects ten eligible photos by local TF-IDF cosine similarity and reranks each batch with saved DINO vectors.
The published category, broad class and owner-saved traits supply the text. The feed exposes raw visual
`similarity` and a separate ranking `matchScore`. The PostgreSQL lexical index refreshes from listing snapshots and catalog updates. [Internal request and response contract](src/Services/Matching/README.md#internal-visual-suggestions)

With `ListingSnapshots:ConsumerEnabled=true`, a change to either a Lost or a Found projection or photo representation queues a new evaluation. Matching scores eligible pairs with the existing ranking settings and advances the Lost report's version for a new photo pair. Listings reads the version from the service-key-protected `GET /internal/matching/listings/{listingId}/suggestion-updates?revision=...` and rechecks the owner and current source. When the Lost owner's panel is visible, Angular checks the version every 15 seconds and shows **Sugestii noi disponibile** without reordering the current page. [Automatic matching and version contract](src/Services/Matching/README.md#automatic-suggestions-and-update-versions)

Owners can use [the focus endpoints](src/Services/Listings/SmartLost.ListingsService.Api/README.md#focus-on-my-item)
from drafts or suggestions. Apply Listings migrations through `RefreshMergedCategories` and Matching migrations through `AutomaticSuggestions` before rollout.

The AI API accepts authenticated `POST /embeddings`, `POST /photo-analysis` and
`POST /photo-localization` with a raw JPEG or PNG up to 10 MiB and 16 megapixels.
The DINO and Qwen runners handle image preprocessing. The AI host runs up to two DINO
requests and one Qwen request concurrently. Up to 16 DINO requests can wait for up to
30 seconds. Matching uses these routes for real inference. Swagger is available at `http://localhost:8081/swagger` in Development
with Compose, or at `http://localhost:5083/swagger` while `./k8s.sh ui matching` forwards the local Kubernetes Service.
Matching also exposes health endpoints in every environment:

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `/health/live` | Process liveness; runs no checks |
| `GET` | `/health/ready` | Read-only database connectivity and applied-migration check; 200 or 503 |
See the [Matching README](src/Services/Matching/README.md#test-endpoints-development-only) and
[test requests](src/Services/Matching/SmartLost.MatchingService.Api/MatchingService.Api.http).

## Quality and CI

GitHub Actions runs frontend lint and behavior tests on the selected revision in the Linux security and container job. Run `docker build --target checks frontend` locally, or run `npm ci`, `npm run lint` and `npm test` in `frontend/` with Node 24. The [web guide](frontend/README.md) describes session refresh and test coverage.

Container validation also builds the Angular production bundle from the npm lockfile and scans the resulting Nginx image.

| Area | Current configuration |
| --- | --- |
| SDK / target | SDK **10.0.401** pinned exactly in `global.json` and Docker builds. The backend targets `net10.0`. Auth, Listings and Matching runtime images use digest-pinned ASP.NET **10.0.16**. |
| Style / analysis | `.editorconfig`, .NET 10 recommended analyzers, nullable references, warnings as errors |
| Dependencies | Locked restore and direct/transitive NuGet auditing; lock files required with projects; local `dotnet-ef` 10.0.12 and `NMF-Ecore2Code` 2.0.467 pinned in `.config/dotnet-tools.json`; Auth, Listings and Matching Modeling reference `NMF-Basics` 2.0.467 |
| Tests / coverage | All tests must pass; unit tests check Auth migration/model drift, PostgreSQL SQL generation and the NMF Auth and Listings models; **Coverlet** collects unit line coverage; inline workflow gates require **strictly above 80%** overall and on changed executable code; declaration-only interfaces, enums, empty records without primary constructors/members and const-only static classes are recognized regardless of location; 20 inline classifier regression checks, including optional interface method parameters, run before missing-file exceptions |
| Security | Configured Gitleaks history/file scans with redacted diagnostics and one exact historical test-placeholder exception in [`.gitleaksignore`](.gitleaksignore); Trivy dependency, infrastructure and image scans; checksum-pinned tools |
| Dependency updates | [Weekly Dependabot configuration](.github/dependabot.yml) for Actions, NuGet and Docker |

The configured workflows are:

- [CI](.github/workflows/ci.yml): validates one current revision per run: the PR merge
  candidate, the latest push to `main`, or the merge-group/manual target. New commits on a
  PR cancel its superseded runs. Feature-branch pushes need an open PR to trigger CI.
  The aggregate **`CI / Required`** gate requires all validation stages to pass; there are
  no path filters. Job labels show a short commit ID and title.
  Target selection also checks service communication document presence and requires
  diagram updates or review notes alongside affected service changes. This read-only
  check never generates or commits documentation.
- [Validate commit](.github/workflows/validate-commit.yml) builds and checks
  `Aset.slnx` on Linux, Windows and macOS. Docker-backed integration tests run in a
  parallel Linux job. Workflow and security scans and container builds also run
  alongside the build-and-test jobs. CI retains the scanned images and SBOMs.

The workflow executes these exact commands once projects exist (run from the repository root):

```sh
dotnet restore Aset.slnx --locked-mode -p:NuGetAudit=true -p:NuGetAuditMode=all -p:NuGetAuditLevel=low -p:TreatWarningsAsErrors=true
dotnet build Aset.slnx --no-restore --configuration Release --warnaserror
dotnet format Aset.slnx --no-restore --verify-no-changes --severity info
```

AuthService integration tests require a running Docker engine. Testcontainers starts isolated
PostgreSQL 16, applies EF migrations only there, resets data between tests and removes the
container afterward. The suite runs the API in `Testing`, using Npgsql and test-only settings;
it does not use the development database or EF's in-memory provider. See the
[integration test guide](tests/Auth/SmartLost.AuthService.IntegrationTests/README.md).
Reusable request/seeding helpers use scoped EF contexts; connection-isolation tests verify
independent connections while another scope has an active reader.

The current test commands are:

```sh
dotnet test tests/Auth/SmartLost.AuthService.UnitTests/SmartLost.AuthService.UnitTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/unit/SmartLost.AuthService.UnitTests --collect:"XPlat Code Coverage" --settings coverage.runsettings
dotnet test tests/BuildingBlocks/SmartLost.BuildingBlocks.UnitTests/SmartLost.BuildingBlocks.UnitTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/unit/SmartLost.BuildingBlocks.UnitTests --collect:"XPlat Code Coverage" --settings coverage.runsettings
dotnet test tests/Listings/SmartLost.ListingsService.UnitTests/SmartLost.ListingsService.UnitTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/unit/SmartLost.ListingsService.UnitTests --collect:"XPlat Code Coverage" --settings coverage.runsettings
dotnet test tests/Matching/SmartLost.MatchingService.UnitTests/SmartLost.MatchingService.UnitTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/unit/SmartLost.MatchingService.UnitTests --collect:"XPlat Code Coverage" --settings coverage.runsettings
dotnet test tests/Auth/SmartLost.AuthService.IntegrationTests/SmartLost.AuthService.IntegrationTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/integration/SmartLost.AuthService.IntegrationTests
dotnet test tests/Listings/SmartLost.ListingsService.IntegrationTests/SmartLost.ListingsService.IntegrationTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/integration/SmartLost.ListingsService.IntegrationTests

dotnet test tests/Matching/SmartLost.MatchingService.IntegrationTests/SmartLost.MatchingService.IntegrationTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/integration/SmartLost.MatchingService.IntegrationTests --filter 'FullyQualifiedName!=SmartLost.MatchingService.IntegrationTests.ListingsSuggestionFeedTests.BenchmarkExactSearch'
```

The required Matching run excludes the opt-in [exact-search benchmark](docs/MATCHING_VALIDATION.md#exact-search-latency).

All three APIs enable the shared BuildingBlocks profiling, authorization and caching behaviors; the shared registration defaults remain opt-in. Only attributed requests require authorization or use query caching. Matching photo analysis caches successful immutable labels for five minutes after every photo-access check; suggestions and Auth identity remain uncached. Cached results are stored in Redis when `ConnectionStrings:Redis` is set; unit tests use the process-local store, and the Listings/Matching integration suites start a real Redis 8.8 container to verify cross-instance hits, expiry, unreadable entries, outages and photo-access checks on hits (see [query caching](docs/QUERY_CACHING.md)). Stage/AI decorators and AI policies stay in Matching. The [PostgreSQL integration suite](tests/Matching/SmartLost.MatchingService.IntegrationTests/README.md) runs on the pinned pgvector image. It verifies HTTP 409 for competing xmin claims, durable failure after an exhausted lease, pgvector on a fresh database, an upgrade of a `postgres:16-alpine` volume holding a DINOv3 embedding, exact `<=>` cosine distances for known vectors, and the listing snapshot consumer against real RabbitMQ (duplicate, out-of-order and racing-backfill delivery, two replicas, acknowledgement after commit). The Listings suite verifies snapshot staging, routing, a backfill racing a withdrawal and the availability migration. AI deadlines reject late results; real adapters must still cooperate with cancellation to stop underlying work. Query caching needs no database schema change.

Coverlet configuration and the inline coverage/test gates are documented in the
[CI guide](.github/README.md#local-net-commands).
Empty scaffold projects participate in inventory, locked restore, build and formatting.
The coverage assembly check requires reports for executable production code. Projects containing
only parser-verified declaration-only contracts (such as the shared enum) have no executable
lines to collect; adding executable code restores the assembly requirement automatically. The
strictly-above-80% overall and changed-code gates remain in place.
Coverage file paths and project directories use the same separators on Linux, Windows and macOS.
The Listings and Matching unit suites cover their generated NMF implementations.
Listings separately tests manually maintained Domain entities, guarded behavior, domain events,
encapsulation and structural consistency with the Ecore model. TestServer/SQLite tests
exercise public HTTP → CQRS → EF reads, validation, seed idempotency and documentation visibility. EF checks use the real Infrastructure mapping on isolated SQLite and offline Npgsql,
including snapshot drift, configuration and SQL generation. The Listings integration suite
applies, rolls back and reapplies the checked-in migration on PostgreSQL 16 and 17.
[Historical EF verification](docs/LISTINGS_EF_COMPATIBILITY.md) documents the original persistence setup.
Current Listings tests also cover atomic Outbox saves/rollback, nonempty-database upgrade,
read-only inspection, Inspect/Publish composition and real RabbitMQ confirms/returns/restart.
Seed-only tests own the application's lifetime directly, checking no HTTP startup and the
exact Production rejection; WebApplicationFactory is reserved for the running HTTP host.
Matching runtime tests also cover Domain, Application, Infrastructure and HTTP using fakes,
EF InMemory and WebApplicationFactory. Pure interfaces, enums,
empty records without primary constructors or declared members, and const-only static classes
are recognized as declarations when absent from Coverlet; executable generated code remains covered by
the existing gates.
Collection settings live in [coverage.runsettings](coverage.runsettings).
After adding projects, apply formatting locally with `dotnet format Aset.slnx`.

The [main ruleset](.github/main-ruleset.json) is checked in; **activation on GitHub has not been verified**.
It requires an up-to-date PR, an independent approval, resolved discussions and `CI / Required`,
and blocks force-push/deletion. An administrator must complete [GitHub setup](docs/GITHUB_SETUP.md).
The [Azure staging workflow](docs/DEPLOYMENT.md) deploys the validated `main`
commit after `CI / Required` passes when the staging environment, Azure identity
and deployment switch are configured. It publishes the validated release images
two at a time. The Auth, Listings and Matching migration jobs each use the release
image for that execution, and all three must succeed before rollout. The reusable
deploy job uses the GitHub `staging` environment secrets for Azure OIDC login.
No README-writing workflow is configured.

## Development conventions

Reusable persistence mechanics live in BuildingBlocks.Infrastructure as separate transaction,
unit-of-work and Outbox-coordinator components. Service DbContexts own their EF model;
service adapters retain error/event mapping rather than copying infrastructure lifecycle code.

Each query, command, handler and validator lives in its own file named after the type,
even when the declaration is small. Request attributes stay on the query or command.

Listings query results use records named `CategoryDto`, `PhotoDto`, `ListingSummaryDto`
and `ListingDetailsDto` in [Application/Dtos](src/Services/Listings/SmartLost.ListingsService.Application/Dtos/).
HTTP input contracts keep the `Request` suffix in the API layer.

AuthService uses AutoMapper 16.3.0 to map API request DTOs to Application commands.
Profiles are registered through the API's `AddApiMapping` extension; domain entities retain their factory
methods and invariants. See [mapping setup](docs/AUTHSERVICE.md#object-mapping).

Use PascalCase types/methods, `I`-prefixed interfaces, camelCase locals/parameters, `_camelCase`
private fields, Allman braces, four spaces and file-scoped namespaces. Detailed enforced rules
and review conventions are in [coding standards](docs/CODING_STANDARDS.md).
MediatR commands return `Result<T>` for expected business failures. FluentValidation checks
commands before handlers execute, including direct mediator calls; validators run sequentially.
`[Authorize]` on an Application request enables the shared opt-in authorization behavior:
it requires an authenticated `ICurrentUser` and can require an exact claim through
`[Authorize("claimType", "claimValue")]`. Unattributed requests remain public; HTTP endpoints
still use ASP.NET Core `[Authorize]` for endpoint admission.
Paginated queries can implement `IPaginatedRequest` and derive their validator from
`BasePaginatedValidator<T>`: `PageIndex` starts at zero and `PageSize` must be 1–100.
Repository pagination returns `PageSlice<T>` with the total filtered count before paging;
applications can map it to `PagedResult<TDto>`. These utilities have no consuming endpoint yet.
Only explicit `DomainException` errors become results; generic exceptions and cancellation
propagate. HTTP success codes belong to endpoints, not application results.

AuthService centralizes username/email lookup normalization in its Domain using
`Trim().ToUpperInvariant()`. `UserAccount.Create` derives both normalized keys, and
`ChangeIdentity` updates original values and keys together after validating both inputs.
Display values retain their casing; normalized columns have unique database indexes.
See [identity conventions](docs/AUTHSERVICE.md#user-identity-normalization).

Microservice projects live under `src/Services/<Service>/`, shared libraries under
`src/BuildingBlocks/`, and tests under `tests/<Service>/` or `tests/BuildingBlocks/`.
All appear in `Aset.slnx`, have unique names and commit their
package locks. Production code requires both unit and integration test projects.
Standalone AI applications live under `AIModels/` and appear only in `AIModels.slnx`, with
their own configuration and package locks. CI excludes this folder from project inventory and
restore/build/format/test checks. Repository-wide security scans still apply; AI inference is checked locally.
See [adding the first service](.github/README.md#adding-the-first-service).
Follow [AGENTS.md](AGENTS.md): update this README and the affected module README in the same
change as code/configuration, using relative links and verified, secret-safe examples.

## Further reading

- [Matching journey verification, exact-search latency, real ONNX retrieval and Swagger walkthrough](docs/MATCHING_VALIDATION.md)
- [Published suggestions performance](docs/MATCHING_PERFORMANCE.md)
- [Published text-first matching and frontend handoff](docs/MATCHING_TEXT_FIRST.md)
- [Suggestions work budget, rate limiting and client behavior](src/Services/Listings/SmartLost.ListingsService.Api/README.md#suggestions-and-not-my-item)
- [Earlier category-first and hybrid suggestions evaluation](docs/MATCHING_CATEGORY_EVALUATION.md)
- [Earlier global label tie-breaker evaluation](docs/MATCHING_LABEL_EVALUATION.md)
- [Attribute-driven query cache: implementation, flow, AOP explanation and observation commands](docs/QUERY_CACHING.md)
- [Local Kubernetes Listings/Matching/PostgreSQL/Redis setup, migration Jobs and lifecycle](deploy/kubernetes/README.md)

- [Listings Domain / EF Core verification and historical NMF findings](docs/LISTINGS_EF_COMPATIBILITY.md)
- [BPMN process models for three teams of two: editable diagrams, previews and responsibilities](docs/bpmn/README.md)
- [Two MDD iterations, commit evidence, current verification and team submission checklist](docs/MDD_ITERATIONS.md)
- [Design patterns used in the project, source evidence and six-member presentation allocation](docs/DESIGN_PATTERNS.md)
- [Separate design pattern presentation folders for members 1–6](docs/design-patterns/README.md)
- Requirements analysis for the semester MVP, Azure delivery and future UML/C4 modelling: [Google Docs](https://docs.google.com/document/d/1AYPYDg9ku5bWQCnwcyzXk9HWsxV3w5WU/edit)
- [Member 1 UML Use Case and C4 System Context diagrams](docs/diagrams/member-1/README.md)
- [Member 2 UML Class and C4 Container diagrams](docs/diagrams/member-2/README.md)
- [Member 3 authentication UML Sequence and C4 Component diagrams](docs/diagrams/member-3/README.md)
- [Member 4 publication UML Activity and Listings C4 Component diagrams](docs/diagrams/member-4/README.md)
- [Member 5 matching UML Sequence and C4 Component diagrams](docs/diagrams/member-5/README.md)
- [Member 6 Azure UML Deployment and hybrid C4 Deployment diagrams](docs/diagrams/member-6/README.md)
- [SmartLost description, proposed C4 architecture and user flow](docs/SMARTLOST.md)
- [Repository agent and documentation rules](AGENTS.md)
- [Infrastructure, coverage and contributor onboarding](.github/README.md)
- [C# coding standards](docs/CODING_STANDARDS.md)
- [GitHub protections and security setup](docs/GITHUB_SETUP.md)
- [Azure staging runbook for Terraform, database setup and Container Apps workloads](deploy/azure/README.md)
- [Start and stop the Azure staging apps for demos](deploy/azure/README.md#start-and-stop-staging-for-demos)
- [Scale Azure outbox workers to zero](deploy/azure/README.md#scale-outbox-workers-to-zero)
- [Scale Azure Matching to zero](deploy/azure/README.md#scale-matching-to-zero)
- [Reduce idle Azure Container Apps costs](deploy/azure/README.md#reduce-idle-container-apps-costs)
- [Deployment plan and activation requirements](docs/DEPLOYMENT.md)
- [Azure student resource/CI proposal and USD 100 budget assumptions](docs/AZURE_STUDENT_ARCHITECTURE.md)
- [AuthService module README](docs/AUTHSERVICE.md)
- [Shared building blocks and reuse guide](docs/BUILDING_BLOCKS.md)
- [Standalone AI solution and local inference](AIModels/README.md)

The auth service database schema and API surface are documented above. The SmartLost description
still includes the proposed implementation sequence for future services.
