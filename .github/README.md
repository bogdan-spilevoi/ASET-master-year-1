State of the art document: https://docs.google.com/document/d/1nekTY-JLJy6yUd-d2oyPpD-WZMmQjLqb/edit

# GitHub Actions infrastructure

All CI orchestration lives directly in [workflow YAML](workflows/). There are no standalone
CI helper scripts or separate build framework. Workflow steps use `dotnet`, Coverlet, Git,
and the hosted runners' native shells. Start with the [repository README](../README.md).

## Workflows and outputs

| Workflow/job | Responsibility |
| --- | --- |
| [`ci.yml`](workflows/ci.yml): `revisions` | Select the current revision and changed-code baseline; enforce service communication documentation review |
| [`ci.yml`](workflows/ci.yml): `validate` | Call the reusable workflow once for the selected revision |
| [`ci.yml`](workflows/ci.yml): `required` | Expose the stable `CI / Required` merge gate |
| [`deploy-staging.yml`](workflows/deploy-staging.yml) | Publish the images from the successful `main` run, run private migration jobs, apply the staging Terraform plan and smoke-test Azure |
| [`validate-commit.yml`](workflows/validate-commit.yml): `build-test` | Microservice solution inventory, locked restore, build, formatting/analyzers, Coverlet/unit tests, integration tests, passing-test checks |
| [`validate-commit.yml`](workflows/validate-commit.yml): `security` | Workflow lint, Gitleaks, Trivy, container creation and SBOMs |

Pushes to `main`, PRs to all target branches, merge groups and manual dispatch are supported.
Each run validates one revision: the PR merge candidate, push head, merge-group candidate,
or manually selected revision. Feature branches without a PR do not run CI on push.
New updates cancel superseded runs for the same PR; main, merge-group and manual runs are
retained. No path filters skip checks. `CI / Required` fails if target selection or validation
fails or is skipped; it is skipped when the whole run is cancelled so cancellation can finish.

The target-selection job also checks that each service has a Mermaid
`src/Services/<Service>/COMMUNICATION.md`. Changes to non-Markdown files under a
service or its `tests/<Service>/` directory require changing that document in the
same candidate. Shared `src/BuildingBlocks/` or `src/Contracts/` non-Markdown changes or root
`docker-compose*.yml`/`.yaml` changes require reviewing all service documents.
Pure documentation changes do not trigger this review requirement. Entirely removed
services do not need a remaining diagram. Renames are treated as deletion plus addition.
If communication is unchanged, add a specific explanation to the document's review
notes. The check validates presence and a document diff, not the diagram's meaning;
reviewers must verify accuracy. It uses the same candidate/baseline as coverage on
PR, main-push, merge-group and manual runs and never writes documentation.

Each revision builds and runs unit tests on Linux, Windows and macOS. A separate Linux job
builds the solution and runs the Docker-backed integration tests alongside those jobs. Tests
must provision isolated dependencies and clean them up.
The standalone [AI solution](../AIModels/README.md), `AIModels/AIModels.slnx`,
is excluded from CI project inventory, restore/build/format/CLI checks and tests.
Microservices, libraries and their tests must belong to `Aset.slnx`; project name and
package-lock checks cover that scope. Repository-wide Gitleaks and Trivy scans still
include tracked AI source and dependency locks.
AuthService integration tests provision PostgreSQL 16 through Testcontainers, apply EF migrations
to that disposable instance and reset its data between tests. No manual test database setup
or local settings file is required. Docker unavailability fails the suite; tests are not skipped.
The workflow does not connect to a shared application database. Missing projects are an explicit
bootstrap state; once production code exists, both unit and integration suites are mandatory.
Workflow lint and security scans still run in bootstrap. Trivy has no dependency/manifests to
assess until those files exist.

TRX and Coverlet Cobertura reports are retained as `tests-<commit>-<OS>` for 14 days. The Linux
integration artifact uses the `-integration` suffix. When Dockerfiles exist, `containers-<commit>`
retains the CycloneDX SBOMs, Dockerfile manifest and image archives outside the staging bundle
for 7 days. Packaging uses the repository root as the context for service and infrastructure
images and `frontend/` for the Angular/Nginx image.
On a push to `main`, CI also builds and scans three migration images and bundles them with the
six release application images in `release-containers-<commit>` for 7 days. The Zstandard
archive stores shared image layers once. Staging downloads it from the same run after
the required gate passes.

## Coverlet coverage and test gates

Validation job labels show a short commit ID and commit title instead of the full commit hash.
The selected revision is checked using its full ID. Intermediate commits are not separately
built or tested; later commits can fix earlier mistakes without rewriting branch history.
Gitleaks still scans reachable commit history for secrets, including removed secrets.
Both Gitleaks scans print redacted finding details. The root [`.gitleaksignore`](../.gitleaksignore)
records one reviewed historical false positive: the `replace-*` placeholder in the Auth outbox
rejection test. Its exact commit/file/rule/line fingerprint is excluded; new findings still fail.
Changing the current file alone cannot clear a finding retained in Git history.

[Coverlet collector settings](../coverage.runsettings) produce Cobertura reports during unit
execution through VSTest. Coverage collection uses Coverlet, and the inline workflow step reads
those reports to enforce **strictly above 80%** overall and on changed executable lines. It
merges line hits across suites without averaging percentages or double-counting lines. No
external coverage service or access token is required.

Coverage paths are resolved against the checkout and Cobertura source roots. Both report paths
and production project directories use `/` separators before comparison, including on Windows.

Production projects under `src/Services`, `src/BuildingBlocks` and `src/Contracts` are
inventoried, locked, built and analyzed. Every executable production assembly must appear in the reports, and every changed source file containing
added lines must appear in coverage, except declaration-only contracts with no executable code:
pure interfaces, enums, empty records without primary constructors or declared members,
and static classes containing only const fields.
The changed-line gate recognizes these with the C# parser bundled with PowerShell,
regardless of folder or filename. Interface method parameter defaults, enum values and const fields are compile-time constants;
mixed implementation files and interfaces with executable bodies or initializers still
require coverage. Static readonly fields and static constructors still require coverage.
The empty-record rule includes attribute-only marker queries such as Listings
`GetCategoriesQuery`: attributes are metadata, while its handler/cache behavior has the
executable code. It applies only when Coverlet omits the file; positional records and
records with any declared member still require coverage. Invalid C# syntax is never
accepted as a declaration-only exception. Twenty inline regression fixtures exercise
the classifier in each build/test job, including mixed files and record implementations.
Coverlet omits these declaration-only files from executable
line counts. The assembly check evaluates MSBuild's
`Compile` items; genuinely empty scaffold projects have no executable coverage to collect.
A source-bearing assembly absent from Coverlet is accepted only when every non-generated
Compile item passes the declaration-only parser. Four additional inline regression cases
cover enum-only/multiple-contract assemblies, mixed executable sources and an empty list.
Adding executable code restores the assembly requirement automatically; there is no
project-name or directory exemption for contracts.
Missing reports, absent executable assemblies, or empty executable coverage fail.
Only instrumented executable C# lines count; comments and blank lines do not. Test assemblies
and generated `bin`/`obj` files are excluded.

Changed-code coverage compares the PR merge candidate to its target branch SHA, a main
push to its pre-push SHA, and a merge-group candidate to its base SHA. Manual feature-branch
runs compare to the merge base with `main`; a manual run on `main` has no changed lines.
If a push's previous tip is unavailable, coverage compares the current revision to Git's
empty tree. This does not enumerate or execute historical revisions.

Every test project must produce a TRX with at least one executed test and all tests passing.
Failed, skipped, missing and inconclusive results fail CI. Test output starts in fresh hosted
checkouts. `global.json` selects **VSTest**; switching to Microsoft.Testing.Platform requires
changing the coverage integration as well.

The required Matching integration run filters out `ListingsSuggestionFeedTests.BenchmarkExactSearch`.
Run the benchmark separately using the [Matching validation guide](../docs/MATCHING_VALIDATION.md#exact-search-latency).

## Local .NET commands

These are the exact restore/build/format commands used in the workflow, run from the repository
root:

```sh
dotnet restore Aset.slnx --locked-mode -p:NuGetAudit=true -p:NuGetAuditMode=all -p:NuGetAuditLevel=low -p:TreatWarningsAsErrors=true
dotnet build Aset.slnx --no-restore --configuration Release --warnaserror
dotnet format Aset.slnx --no-restore --verify-no-changes --severity info
```

Use `dotnet format Aset.slnx` to apply formatting. The following commands run the current test
projects with the exact CI flags:

```sh
dotnet test tests/Auth/SmartLost.AuthService.UnitTests/SmartLost.AuthService.UnitTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/unit/SmartLost.AuthService.UnitTests --collect:"XPlat Code Coverage" --settings coverage.runsettings
dotnet test tests/BuildingBlocks/SmartLost.BuildingBlocks.UnitTests/SmartLost.BuildingBlocks.UnitTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/unit/SmartLost.BuildingBlocks.UnitTests --collect:"XPlat Code Coverage" --settings coverage.runsettings
dotnet test tests/Listings/SmartLost.ListingsService.UnitTests/SmartLost.ListingsService.UnitTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/unit/SmartLost.ListingsService.UnitTests --collect:"XPlat Code Coverage" --settings coverage.runsettings
dotnet test tests/Auth/SmartLost.AuthService.IntegrationTests/SmartLost.AuthService.IntegrationTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/integration/SmartLost.AuthService.IntegrationTests
dotnet test tests/Matching/SmartLost.MatchingService.IntegrationTests/SmartLost.MatchingService.IntegrationTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/integration/SmartLost.MatchingService.IntegrationTests --filter 'FullyQualifiedName!=SmartLost.MatchingService.IntegrationTests.ListingsSuggestionFeedTests.BenchmarkExactSearch'
```

CI uses the same Coverlet settings from the event checkout (`../policy/coverage.runsettings`)
while checking each revision. Overall/changed-line and TRX pass/fail gates run directly inside
GitHub Actions, not through a local runner script. Raw `dotnet test` collects coverage but does
not by itself enforce those workflow gates.

AuthService unit tests also check that the PostgreSQL model matches its migration snapshot
and validate generated migration SQL without a live database. A model change without a
corresponding migration fails the existing unit-test job. The local EF tooling and database
commands are documented in the [AuthService guide](../docs/AUTHSERVICE.md#database-and-migrations);
CI does not apply migrations to an application database. The Auth Outbox migration and
finite worker are included in the root solution; the existing Dockerfile discovery also
builds/scans the worker image. Unit tests cover transport contracts with a fake HTTP handler
and worker execution; PostgreSQL integration tests cover Outbox rollback and concurrent
claims. Coverage gates have not been relaxed.

The [Listings model suite](../tests/Listings/SmartLost.ListingsService.UnitTests/README.md)
loads the NMF Modeling assembly for Coverlet and checks XMI round trips, metadata,
containment, identity and observable generated model behavior. It runs on all unit-test
matrix platforms through the existing discovery loop. It does not need Docker.

## Adding the first service

1. Put each service project under `src/Services/<Service>/<ProjectName>/`, shared
   libraries under `src/BuildingBlocks/<ProjectName>/`, and test projects under
   `tests/<Service>/<ProjectName>.UnitTests/` and `tests/<Service>/<ProjectName>.IntegrationTests/`.
   Shared-library tests belong under `tests/BuildingBlocks/<ProjectName>.UnitTests/`.
2. Add every microservice/library/test project to `Aset.slnx` with `dotnet sln Aset.slnx add <project.csproj>`.
   Project names must be unique, and all projects must target `net10.0`.
   Create a focused `src/Services/<Service>/<Service>.slnx` listing that service's
   projects, required shared libraries and tests under `tests/<Service>/`. Follow
   [Auth.slnx](../src/Services/Auth/Auth.slnx) for grouping and relative paths.
   [BuildingBlocks.slnx](../src/BuildingBlocks/BuildingBlocks.slnx) lists only the
   shared libraries and their own tests. Each solution references `.csproj` files
   directly; the root solution does not nest the focused solutions. CI continues
   to validate all projects through `Aset.slnx` and checks its complete inventory.
3. Reference each service from its tests. Use VSTest-compatible projects with
   `Microsoft.NET.Test.Sdk` and a test framework/adapter such as xUnit. Unit projects must
   reference `coverlet.collector` with `PrivateAssets="all"`; missing collection fails CI.
4. Run `dotnet restore Aset.slnx` locally and commit every `packages.lock.json`.
   For deliberate package updates run `dotnet restore Aset.slnx --force-evaluate` and review
   the lock changes. CI never refreshes locks.
5. Add real unit and integration tests. No tests may be skipped in CI.
6. Add a service Dockerfile when ready: multi-stage .NET 10 build, digest-pinned base images,
   non-root runtime user, no credentials, and repository-root build context.
7. Add the module README and update the root README with verified responsibilities, ownership,
   API/configuration and commands in the same change. Match solution folders to the
   physical service/library/test grouping so Rider and file explorers stay consistent.

## Maintenance and deployment

Actions are pinned by commit; scanner binaries (Gitleaks, Trivy, actionlint) are pinned by version
and checksum directly in the security job. Dependabot is configured for Actions, NuGet and
Docker. SDK and scanner version/checksum updates require a deliberate change to their configuration.

See [GitHub setup](../docs/GITHUB_SETUP.md) for the administrator-managed
[main ruleset](main-ruleset.json). Complete the
[staging deployment setup](../docs/DEPLOYMENT.md) before enabling deployments.
The `deploy-staging` job uses `secrets: inherit` so the local reusable workflow can
resolve the secrets from its GitHub `staging` environment.
Any future README-writing automation must follow [AGENTS.md](../AGENTS.md#readme-automation).
