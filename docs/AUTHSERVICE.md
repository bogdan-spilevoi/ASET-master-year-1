# AuthService

A .NET 10 authentication microservice for the ASET solution. It exposes register, login, refresh, current-user and email confirmation endpoints, issues JWTs, queues compact encrypted-token confirmation requests atomically into the PostgreSQL Outbox (`auth.email.confirmation_requested`) for post-commit SMTP delivery with retry (`SmartLost.AuthService.Worker` in `Email` mode targeting `Mailpit` in local dev), and publishes profile events to RabbitMQ in `Publish` mode. An alternative finite HTTP transport is available in `Batch` mode.

## Architecture

The Auth solution groups its runtime and modeling projects under `src/Services/Auth/`. Its unit and integration
test projects live under `tests/Auth/`. The solution uses the same Auth grouping:

- `SmartLost.AuthService.Api`: HTTP contracts/controllers, safe confirmation HTML page renderer,
  authentication setup and composition.
- `SmartLost.AuthService.Application`: MediatR commands, FluentValidation validators,
  auth responses, integration event type constants (`auth.email.confirmation_requested`)
  and repository/password/token/email-confirmation abstractions.
- `SmartLost.AuthService.Domain`: `UserAccount` and `RefreshSession` aggregate roots,
  the `RefreshToken` history entity, `EmailConfirmationToken`, domain guards, domain
  events and shared Auth error definitions.
- `SmartLost.AuthService.Infrastructure`: EF Core/Npgsql, password hashing, JWT issuance,
  persistent refresh-token sessions, hashed email confirmation tokens queued into Outbox,
  SMTP Outbox publisher (`AuthOutboxEmailPublisher`) via shared `IEmailSender`, atomic
  Outbox staging and profile HTTP delivery.
- [`SmartLost.AuthService.Worker`](../src/Services/Auth/SmartLost.AuthService.Worker/README.md):
  Auth Outbox host for profile publication to RabbitMQ (`Publish`), confirmation delivery
  over SMTP (`Email`) or bounded profile delivery over HTTP (`Batch`).

Open [Auth.slnx](../src/Services/Auth/Auth.slnx) for this service, its shared
BuildingBlocks dependencies and its unit/integration test projects. These are the
same projects listed in [Aset.slnx](../Aset.slnx); the focused solution creates no
new code dependency or copy. Tests remain physically under `tests/Auth/`.
The root solution also contains the BuildingBlocks test project and remains the
main CI entry point.

Application depends on Domain; Infrastructure implements Application abstractions; API
composes both. Each layer references the appropriate [building blocks](BUILDING_BLOCKS.md).
The pipeline is `Profiling → ExceptionToResult → Authorization → Validation → Caching → Transaction → Handler`.
Profiling records operation metadata; authorization acts on attributed requests. No Auth
request has a cache attribute, so credentials, tokens and current identity bypass caching.
The sole Auth query, GetCurrentUserQuery, reads the current JWT claims directly; caching
adds no useful data-read saving and would require identity-scoped keys.
Expected duplicate/credential errors are returned as `Result<AuthResponse>`, and explicit domain exceptions can be mapped
to results. Other exceptions propagate to the sanitized API error handler.
RegisterUserCommand and LoginUserCommand implement ITransactionalCommand. Their handler
stages changes and the transaction behavior calls AuthUnitOfWork.SaveChangesAsync and
commits before returning success. Validation/authorization run before a transaction opens.
GetCurrentUserQuery and RefreshTokenCommand bypass the transaction wrapper. Refresh
keeps its own EF save and persists replay revocation even when returning a failure Result.
Direct session-service calls outside the pipeline retain their existing EF-owned save.

The database is not shared with other services.

## Domain aggregates, guards and events

`UserAccount` and `RefreshSession` derive from the shared `AggregateRoot<Guid>`.
The user aggregate owns identity and password-hash changes. A refresh session has its own
lifecycle and rotation/concurrency boundary; `RefreshToken` remains an `Entity<Guid>`
representing a session's token history. Physical user/session/token foreign keys remain
inside the Auth database and are unchanged.

The models use the shared `Guard` and service-owned
[`AuthErrors`](../src/Services/Auth/SmartLost.AuthService.Domain/Errors/AuthErrors.cs).
Guard failures throw `DomainException`, which the existing MediatR behavior converts to
`Result.Failure`. Public identity constraints are validation errors; invalid internal
hash/reference/timestamp state is classified as a failure and sanitized by the HTTP adapter.
Inactive-session rotation uses the existing unauthorized refresh-token error.
Handlers still return expected duplicate/credential errors directly, now using the same
error definitions as Infrastructure. Error codes and existing HTTP response contracts are
preserved.

- Usernames are required and contain 3–100 characters after trimming; email is required
  and at most 256 characters after trimming. Normalized lookup keys must also fit their
  mapped lengths. Email format remains an application-validator responsibility.
- Identity changes validate both values and compute both keys before mutating the model.
  Reassigning the same trimmed identity does not create another event.
- Password hashes must be nonblank. Session/token factories require referenced objects
  with assigned IDs and nonblank token hashes of at most 64 characters. Hash encoding and
  cryptographic generation remain Infrastructure responsibilities.
- Creation/expiry/rotation timestamps supplied to the models must be nondefault UTC values.
  Session construction accepts a past expiry for representing an expired session; rotation
  requires an active session and a different hash. `Rotate(hash, nowUtc)` accepts the time
  already read by the refresh flow; omitting it uses the current UTC time.
- A newly created history entry must match its session's current hash. History entries are
  created after session creation or rotation, never by changing an old history row.

The [domain events](../src/Services/Auth/SmartLost.AuthService.Domain/Events/) are immutable
records implementing `IDomainEvent`, each with its own assigned event ID:

| Event | Trigger | Payload beyond event ID/time |
| --- | --- | --- |
| `UserAccountCreated` | User factory succeeds | User ID, trimmed username/email and identity version |
| `UserIdentityChanged` | An existing identity actually changes | User ID, new username/email and identity version |
| `RefreshSessionCreated` | Session factory succeeds | Session ID, user ID and absolute expiry |
| `RefreshSessionRotated` | Active session changes its current hash | Session ID and user ID |

Events contain no passwords, password hashes, refresh-token values/hashes or access tokens.
User identity events contain personal data and are local domain events, not approved public
integration payloads. `DomainEvents` is explicitly ignored in both EF aggregate mappings;
the event collection itself is not persisted as an EF relationship.

User-profile events are now staged into Outbox automatically by `AuthDbContext`; see below.
Session creation/rotation events remain local and are cleared after a successful save.
Replay/concurrency revocation still uses its existing atomic database update and emits no
integration event. Profile messages cannot revoke JWTs or refresh sessions at another service.

Invalid-entity assertions expect `DomainException` rather than argument exceptions.
The standalone normalization utility retains its argument-exception contract. Shared
primitive tests exercise domain guards/events; Auth tests cover event-to-profile mapping,
identity versions, session-event filtering and rejected transaction boundaries.

## Auth Outbox

The [service communication diagrams](../src/Services/Auth/COMMUNICATION.md) show
registration/login, refresh/replay and the separate outbox delivery flow against the
current implementation. The older member diagrams below cover a different scope.

`AddAuthOutbox` adds `OutboxMessages` and `Users.IdentityVersion` (existing users start at 1).
Identity changes increment this concurrency token; concurrent profile updates fail instead
of publishing competing versions. Repository-based profile conflicts map to HTTP 409 with
`auth.identity_conflict`. Existing users are not automatically backfilled into the queue.

Both sync and async `AuthDbContext.SaveChanges` stage selected events before the EF save.
User/session/token rows and Outbox rows therefore commit together. The context clears captured
domain events only after the save commits; failures retain pending events/staged rows, and
repeated staging in the same context preserves message IDs. Discard a failed operation's
context before retrying the business operation. Events must not be manually published or
cleared before that commit.

AuthDbContext inherits shared OutboxDbContext and contains only DbSets and EF model
configuration. The separate shared DomainEventOutboxCoordinator stages/clears events.
AuthUnitOfWork is a thin EfUnitOfWork<AuthDbContext> adapter retaining Auth repository
error mapping; shared EfUnitOfWork/EfTransaction own begin/commit/rollback/disposal.
There are no pipeline transaction methods in AuthDbContext.

Auth supports EF-owned automatic transactions and explicit transactions owned by its unit of work.
With a pipeline transaction, SaveChanges stages Outbox messages but retains domain events;
only the final successful commit clears the saved aggregates. Repeated saves preserve
Outbox IDs and do not duplicate messages. Rollback or disposal without commit retains
events on the entity references and clears the change tracker, so discarded work cannot
be saved accidentally by a subsequent operation. Nested transactions, unrelated explicit
transactions, ambient transactions and disabled automatic transactions remain rejected
for the applicable event-save/begin boundaries. No schema migration is needed.

`AuthOutboxEventMapper` exports only `UserAccountCreated` and `UserIdentityChanged`, using
stable types `auth.user.created` / `auth.user.identity_changed`, contract version 1 and payload
`userId`, `userName`, `identityVersion`. The source event ID/time is preserved. Email and
security/session data are excluded. Receivers must atomically deduplicate IDs and reject
older/equal identity versions. No consumer endpoint has been implemented.

The [Auth Worker guide](../src/Services/Auth/SmartLost.AuthService.Worker/README.md) documents
RabbitMQ bindings, SMTP delivery, the alternate HTTP batch configuration and the shared
retry/dead-letter policy. The API commits to its database independently of transport
availability. The Publish worker completes profile rows after broker confirmation. No cloud schedule/deployment is enabled.

See the [Member 3 authentication diagrams](diagrams/member-3/README.md) for a UML
sign-in/session sequence and a C4 component view. They distinguish the current
backend from the Angular and sign-out work required for the semester.

## Object mapping

The API references `AutoMapper` 16.3.0. `Program.cs` calls `AddApiMapping`, defined in
[`DependencyInjection`](../src/Services/Auth/SmartLost.AuthService.Api/DependencyInjection.cs), to register profiles
from the API assembly through `AddAutoMapper`, using public constructors for record destinations. The core package
includes dependency injection support; no separate DI package is needed.

[`AuthMappingProfile`](../src/Services/Auth/SmartLost.AuthService.Api/Mapping/AuthMappingProfile.cs) maps
`RegisterRequest` to `RegisterUserCommand`, `LoginRequest` to `LoginUserCommand`,
`RefreshRequest` to `RefreshTokenCommand` and `ConfirmEmailRequest` to `ConfirmEmailCommand`.
Controllers inject `IMapper` and send the mapped commands through the existing MediatR
validation pipeline. Mapping copies input values; validation and normalization remain in
Application and Domain. Domain entities are created through their factory methods.

Add API contract mappings as `Profile` classes under the API's `Mapping` folder; profiles in
that assembly are discovered automatically. If a future layer owns its own mappings, register
its profile assembly explicitly at the composition root and reference AutoMapper there.

AutoMapper uses a dual license. Configure a valid key, when required by its terms, through
the `AUTOMAPPER_LICENSE_KEY` environment variable; never commit a key. For Compose, pass
that variable into `auth-service` explicitly when using a key; host environment variables
are not automatically forwarded to containers. See the official
[license configuration](https://docs.automapper.io/en/stable/License-configuration.html).

## User identity normalization

[`UserIdentityNormalizer`](../src/Services/Auth/SmartLost.AuthService.Domain/Identity/UserIdentityNormalizer.cs)
defines the service's lookup policy: reject blank values, trim surrounding whitespace and
apply `ToUpperInvariant()`. Both login and entity creation use this one policy. Login uses
email only. Normalized usernames and emails remain unique under that policy; stored display
values retain their original casing after trimming.

`UserAccount.Create(userName, email, createdAtUtc)` derives `NormalizedUserName` and
`NormalizedEmail` internally. Callers cannot supply inconsistent normalized values.
`ChangeIdentity(userName, email)` validates both inputs before updating any identity field,
then changes the originals and their lookup keys together. This domain method is not
exposed through an API endpoint; application code using it must handle uniqueness before
persistence. The database retains unique indexes on both normalized columns.
Registration rejects an existing normalized username or email with HTTP 409 and code
`auth.account_exists`. If concurrent requests pass the initial check, the repository maps
PostgreSQL violations of these unique indexes to a conflict through the exception-to-result
pipeline. The response identifies `UserName` or `Email` for these database conflicts and
does not expose database error details.

The normalization policy belongs to AuthService's Domain, not the shared building blocks.
The initial migration includes both normalized columns and their unique indexes.

## Local development and containers

Restore and build only the Auth solution from the repository root:

```sh
dotnet restore src/Services/Auth/Auth.slnx --locked-mode
dotnet build src/Services/Auth/Auth.slnx --no-restore --configuration Release --warnaserror
```

Building the solution compiles its test projects without executing them. Test
commands are documented in [Quality and CI](#quality-and-ci).

### Docker files

- [`docker-compose.yml`](../docker-compose.yml) starts the auth API and its PostgreSQL database.
- [`src/Services/Auth/SmartLost.AuthService.Api/Dockerfile`](../src/Services/Auth/SmartLost.AuthService.Api/Dockerfile) builds the API image.
- [`appsettings.example.json`](../src/Services/Auth/SmartLost.AuthService.Api/appsettings.example.json) is the local API/EF configuration template.
- [`appsettings.Docker.example.json`](../src/Services/Auth/SmartLost.AuthService.Api/appsettings.Docker.example.json) is the container configuration template.

The Docker build image is `mcr.microsoft.com/dotnet/sdk:10.0.401`, matching the exact SDK
required by `global.json`. Update both together when changing the SDK; the floating `sdk:10.0`
tag can advance to an incompatible patch while SDK roll-forward is disabled.

The Dockerfile uses the repository root as its build context so the API's Application,
Domain and Infrastructure references, shared build configuration and package locks are
available during restore. It uses locked restore and starts `SmartLost.AuthService.Api.dll`.
Local settings are excluded from the Docker build context. Compose mounts
`src/Services/Auth/SmartLost.AuthService.Api/appsettings.Docker.json` at `/app/appsettings.json` read-only;
a missing file fails container creation instead of creating an empty directory.

### Start the stack

```sh
cp src/Services/Auth/SmartLost.AuthService.Api/appsettings.example.json src/Services/Auth/SmartLost.AuthService.Api/appsettings.json
cp src/Services/Auth/SmartLost.AuthService.Api/appsettings.Docker.example.json src/Services/Auth/SmartLost.AuthService.Api/appsettings.Docker.json
# replace the JWT signing-key placeholder in the ignored local settings files
docker compose config --quiet
docker compose up -d --wait auth-db
```

For PowerShell, use `Copy-Item` with the same source/destination paths.
Apply the [CLI migrations](#apply-to-a-local-database) to the running database before starting
the API, then start the complete stack:

```sh
docker compose up --build
```

### Stop the stack

`stop` retains containers and data; `down` removes containers/network and retains the named
database volume.

```sh
docker compose stop
```

### Remove the stack

```sh
docker compose down
```

### Remove the stack and volumes

This deletes all local database data.

```sh
docker compose down -v
```

### Local URLs

Compose binds the API and PostgreSQL host ports to IPv4 loopback (`127.0.0.1`).
Containers reach PostgreSQL through `auth-db:5432` on the Compose network.

- API via Docker: `http://localhost:8080`
- API via `dotnet run`: `http://localhost:5048` or `https://localhost:7085`
- PostgreSQL via Docker: `localhost:5432`

### Local configuration

ASP.NET Core loads `appsettings.json` and optional `appsettings.{Environment}.json`
using its built-in configuration providers. Local `appsettings*.json` files are ignored by
Git; only sanitized `appsettings*.example.json` templates are versioned. There is no
additional local configuration loader or user-secrets setup.

| JSON section | Purpose |
| --- | --- |
| `ConnectionStrings:AuthDatabase` | Full PostgreSQL connection string |
| `Jwt` | Issuer, audience, signing key and token lifetime |
| `Smtp` | Used by `SmartLost.AuthService.Worker` (`Worker:Mode=Email`): SMTP host (`localhost` / `mailpit`), port (`1025`), sender address/name and optional credentials/TLS |
| `EmailConfirmation` | API and email worker share a dedicated 32-byte Base64 encryption key. The API sets token expiry (24 hours by default) and the worker uses the public base URL to compose confirmation links |
| `Worker`, `Outbox`, `OutboxDelivery` | Worker mode (`Batch`, `Email` or `Publish`), poll interval, batch size, retry attempts and batch delivery limits |
| `RabbitMq` | Publish worker broker connection, topic exchange and exact queue bindings |
| `Logging`, `AllowedHosts` | Logging and host configuration |

Use `appsettings.json` for local API/EF processes and `appsettings.Docker.json` for Compose
(`auth-service` and `auth-email-worker`).
Both examples use the local database `authservice`, user `authservice`, port `5432` and
password `change-me-dev-db-password`, SMTP port `1025`, `noreply@smartlost.local` and
24-hour confirmation tokens; their DB/SMTP hostnames and link base URLs differ
(`localhost` / `http://localhost:5048/api/auth/confirm-email` vs `auth-db`, `mailpit` /
`http://localhost:8080/api/auth/confirm-email`). In local Kubernetes, the `auth-settings`
ConfigMap sets `Worker:Mode=Email`, `OutboxDelivery:PollInterval=00:00:02`, `Smtp:Host=mailpit`
and `ConfirmationBaseUrl=http://localhost:4200/api/auth/confirm-email`,
while `Jwt__SigningKey` and `ConnectionStrings__AuthDatabase` come from the `auth-credentials` Secret.
The password in `docker-compose.yml` is for this development stack only. If changing it,
keep both local connection strings and the database configuration consistent; keep real
credentials out of committed files. API validates `Jwt` and `EmailConfirmation` options at
startup, while `Worker` (`Email` mode) validates `Smtp` and `Outbox`/`OutboxDelivery` options
on startup; validation messages do not include secret values.

For a local API process after applying migrations:

```sh
dotnet run --project src/Services/Auth/SmartLost.AuthService.Api --launch-profile http
```

Share completed local settings privately with teammates and commit only the templates.
Standard .NET process variables and CLI configuration overrides remain available when
needed; they take priority over JSON settings.

## Database and migrations

`SmartLost.AuthService.Api` owns the `authservice` PostgreSQL database by default.
`ConnectionStrings:AuthDatabase` in the local settings file configures its connection.
[`Persistence/Migrations`](../src/Services/Auth/SmartLost.AuthService.Infrastructure/Persistence/Migrations/) contains
`InitialCreate`, `AddRefreshTokens`, `AddAuthOutbox`, `AddEmailConfirmation` and the model snapshot. The initial migration creates `Users`, its primary key and
unique indexes on `NormalizedUserName` and `NormalizedEmail`. EF tracks applied migrations
in `__EFMigrationsHistory`.

`AddRefreshTokens` creates `RefreshSessions` (user reference, current token hash, absolute
expiry and revocation timestamp) and `RefreshTokens` (unique token hash and session reference).
Old hashes are retained to detect reuse. Foreign keys cascade from Users to sessions to token
history; these references are entirely within AuthService's database.

`AddAuthOutbox` adds the profile-version concurrency column and the `OutboxMessages` table,
including payload, retry/dead-letter and lease state. Apply it before running the updated
API or worker; it is not applied by this code change. The worker accesses only Auth's database.

`AddEmailConfirmation` adds `EmailConfirmed` and `EmailConfirmedAtUtc` to `Users` (reset when
identity email changes) and creates `EmailConfirmationTokens` with a unique `TokenHash` index,
expiration and single-use `UsedAtUtc` timestamps, cascading from `Users`.

[`UserAccountConfiguration`](../src/Services/Auth/SmartLost.AuthService.Infrastructure/Persistence/Configurations/UserAccountConfiguration.cs)
and [`EmailConfirmationTokenConfiguration`](../src/Services/Auth/SmartLost.AuthService.Infrastructure/Persistence/Configurations/EmailConfirmationTokenConfiguration.cs)
implement `IEntityTypeConfiguration<T>` and define the `Users` and `EmailConfirmationTokens`
tables, keys, length limits and unique indexes. `AuthDbContext`
loads entity configurations automatically from its Infrastructure assembly; add each future
entity mapping as a separate class in `Persistence/Configurations`.

Apply migrations explicitly with `dotnet ef database update` before starting the API, in
every environment including the Compose stack. API startup does not create or migrate the
schema. Production code contains no `DatabaseInitializer`, `EnsureCreatedAsync` or
`MigrateAsync` startup call.

Each service owns its migrations alongside its own `DbContext`; these migrations do not
belong in BuildingBlocks or modify another service's database.

### Tooling and design time

Run commands below from the repository root. `dotnet-ef` is pinned to 10.0.12 in
[`.config/dotnet-tools.json`](../.config/dotnet-tools.json), matching EF Core packages.
Infrastructure references `Microsoft.EntityFrameworkCore.Design` privately and emits a
runtime configuration so it can also be the tooling startup project.

```sh
dotnet tool restore
dotnet ef migrations list --no-connect --project src/Services/Auth/SmartLost.AuthService.Infrastructure --startup-project src/Services/Auth/SmartLost.AuthService.Infrastructure --context AuthDbContext
dotnet ef migrations has-pending-model-changes --project src/Services/Auth/SmartLost.AuthService.Infrastructure --startup-project src/Services/Auth/SmartLost.AuthService.Infrastructure --context AuthDbContext
```

[`AuthDbContextFactory`](../src/Services/Auth/SmartLost.AuthService.Infrastructure/Persistence/AuthDbContextFactory.cs)
loads `appsettings.json` and optional environment-specific JSON from the tooling output
folder. Infrastructure copies local API settings there during build, excluding examples
and Docker settings. The environment defaults to Development; standard
`DOTNET_ENVIRONMENT` / `ASPNETCORE_ENVIRONMENT` values can select another environment.
Process variables and CLI arguments override JSON. The factory does not launch the API.
Without local JSON/connection configuration it supplies a localhost connection **without
a password**, sufficient for schema-only commands that do not connect.

For an explicit configuration file, append `-- --SettingsFile /absolute/path/appsettings.json`
to an EF command. An explicitly selected missing file fails instead of falling back.
Run EF commands with their normal build step after editing JSON so copied settings are current.

After modifying the EF model, replace `MigrationName` with a descriptive name and generate
a migration. Review the migration and snapshot, then commit both with the model change:

```sh
dotnet ef migrations add MigrationName --output-dir Persistence/Migrations --project src/Services/Auth/SmartLost.AuthService.Infrastructure --startup-project src/Services/Auth/SmartLost.AuthService.Infrastructure --context AuthDbContext
```

### Apply to a local database

Start PostgreSQL and apply migrations through the CLI after copying and editing the JSON templates:

```sh
docker compose up -d --wait auth-db
dotnet ef database update --project src/Services/Auth/SmartLost.AuthService.Infrastructure --startup-project src/Services/Auth/SmartLost.AuthService.Infrastructure --context AuthDbContext
docker compose up --build
```

`--wait` waits for PostgreSQL's health check before `database update`. The same commands
work in PowerShell: the EF factory reads the copied JSON settings on both platforms.

### Review generated SQL

This command generates a script for review without applying it to a database:

```sh
dotnet ef migrations script --idempotent --output artifacts/auth-migrations.sql --project src/Services/Auth/SmartLost.AuthService.Infrastructure --startup-project src/Services/Auth/SmartLost.AuthService.Infrastructure --context AuthDbContext
```

Review the migration and generated SQL before applying it through the CLI. For other
environments, set `ConnectionStrings__AuthDatabase` to the intended database and run the
same `dotnet ef database update` command using credentials allowed to change the schema.
Deployment remains inactive; no workflow currently applies migrations.

## API surface

| Method | Route | Description |
| --- | --- | --- |
| `POST` | `/api/auth/register` | Creates a new user, enqueues `auth.email.confirmation_requested` and starts a session |
| `POST` | `/api/auth/login` | Authenticates by email and password and creates a token session |
| `POST` | `/api/auth/logout` | Revokes the session identified by the refresh token and returns 204. Browser mode expires both cookies. |
| `POST` | `/api/auth/refresh` | Rotates the session's access and refresh tokens |
| `GET` | `/api/auth/confirm-email?token=...` | Renders a safe HTML confirmation page whose button submits `POST /api/auth/confirm-email` (never consumes the token on `GET`) |
| `POST` | `/api/auth/confirm-email` | Confirms an email address from a `{ "token": "..." }` JSON payload and consumes the single-use token |
| `GET` | `/api/auth/me` | Returns the current account and email confirmation status |
| `POST` | `/api/auth/me/verification-email` | Requests an email confirmation link for the authenticated account |
| `GET` | `/api/auth/authors/{id}` | Public username and email confirmation status |

Login accepts `{ "email": "user@example.com", "password": "your-password" }`; the previous
`userNameOrEmail` field is no longer accepted as a login identifier. Email is required, must
be a valid email address and contain at most 256 characters after trimming.

Register returns 201. Login and refresh return 200. The JSON token contract for API clients
contains `userId`, `userName`, `email`, `accessToken`, `expiresAtUtc`, `refreshToken`
and `refreshTokenExpiresAtUtc`. Angular uses the [browser session contract](#browser-sessions).
`GET /api/auth/confirm-email?token=...` returns `text/html` (200 with confirmation form/button
or 400 without confirm button when `token` is blank) with `Referrer-Policy: no-referrer`,
`X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY` and a restrictive CSP header,
protecting against automated link-scanner pre-consumption. Submitting the confirmation form
calls `POST /api/auth/confirm-email`, which returns 200 with `EmailConfirmationResponse`
(`userId`, `email`, `emailConfirmed`, `confirmedAtUtc`), 400 for missing/invalid/expired
tokens, and 409 if already consumed. (No email-change endpoint exists yet; when added, any
prior unconsumed confirmation tokens should be invalidated or bound to the confirmed address.)
Application errors return `ProblemDetails`: 400 validation,
409 duplicate account or consumed confirmation token, and 401 invalid credentials.
Extensions contain `code`, `traceId` and `errors` (including validation property names).
Unexpected errors return a sanitized 500 problem; exception details remain in server logs.
Malformed bodies/null required fields use ASP.NET validation problems.
In Development, Swagger UI at `/swagger` loads the existing `/openapi/v1.json` document.
Open `http://localhost:8080/swagger` with Compose, `http://localhost:5080/swagger` with local
Kubernetes (`./k8s.sh up`), or `http://localhost:5048/swagger` with the HTTP launch profile. Expand an endpoint, choose **Try it out**, enter the JSON body,
and choose **Execute** to inspect its response. Both UI and OpenAPI are disabled outside
Development. Swagger UI is served by the API through `Swashbuckle.AspNetCore.SwaggerUI`.

## Access-token claims and current user

`GET /api/auth/me` requires the ASP.NET Core bearer-token `[Authorize]` attribute and sends
the Application-layer `[Authorize]` `GetCurrentUserQuery`. The query is protected by the shared
`AuthorizationBehavior`, which reads `ICurrentUser`; register, login and refresh commands have
no attribute and remain public. Future protected commands or queries can use
`[Authorize("claimType", "claimValue")]` for an exact claim requirement.

Auth emits HS256 access JWTs containing `sub` (user GUID), `unique_name`, `email`,
`jti`, `iss`, `aud`, `nbf` and `exp`. No role/permission or `iat` claim is currently
issued. The refresh token is a separate opaque value, not a JWT claim.

The existing `AddBuildingBlocksApi()` call registers scoped `ICurrentUser` with
`HttpCurrentUser`. Application code can inject the interface from
`SmartLost.BuildingBlocks.Application.Authentication` to read identity and token
metadata from the authenticated HTTP principal. Raw and ASP.NET-mapped identity claims
are supported, so the current JWT validation configuration is preserved.

The adapter does not validate JWTs or query users. Signature, issuer, audience and lifetime
checks remain in `Program.cs`. Restricted endpoints must use authorization; current
register/login/refresh routes remain public. The current-user handler uses the authenticated ID to read the latest profile from Auth storage. See [the BuildingBlocks identity guide](BUILDING_BLOCKS.md#current-user-identity)
for properties, null behavior and the required-user-ID method.

## Browser sessions

Angular uses same-origin requests through the web proxy. `X-SmartLost-Session: browser` opts
register, login, refresh and logout into cookie mode. The server checks the request origin
and Fetch Metadata when supplied. Browser refresh and logout send an empty body.

Register, login and refresh set host-only cookies:

| Cookie | Path | Expiration |
| --- | --- | --- |
| `smartlost-access` | `/api` | Access JWT expiry |
| `smartlost-refresh` | `/api/auth` | Absolute refresh session expiry |

Both use `HttpOnly`, `SameSite=Strict` and `Secure`. The Development loopback URL supports HTTP
for local Kind. The response JSON includes account identity, `expiresAtUtc` and
`refreshTokenExpiresAtUtc`. Angular restores these fields when the page loads and keeps them
in memory. A protected request carries the browser marker and `X-SmartLost-User` with the
expected account UUID. Auth and Listings check the signed subject against this UUID, so an
account switch in another tab cannot authorize a request for the previous account.
Browser tabs share an origin Web Lock for cookie changes when available. API clients use
`Authorization: Bearer` and the existing JSON token contract.

## Profile logout

The Angular profile reads `GET /api/auth/me`. Browser logout sends the refresh cookie
to `/api/auth/logout`. Auth revokes the associated session and expires both cookies.
API clients can post `{ "refreshToken": "<refresh-token>" }` to the same route. A retry
or an unknown well-formed token returns 204. A malformed JSON token returns 400. Auth
uses the token hash and session history to revoke the session after access-token expiry.
Previously issued access JWTs expire according to their signed lifetime.

## Refresh tokens

Register and login create independent sessions, allowing separate devices to sign in.
Refresh tokens are opaque, cryptographically random 64-byte values encoded as base64url
(86 characters). The database stores SHA-256 hashes. The raw value is delivered in a cookie
for the browser and in JSON for API clients.
Authentication responses set `Cache-Control: no-store`.

`BrowserSessionTests` exercises cookie flags and JSON metadata, rotation and revocation,
cross-origin rejection, account switches and the JSON token contract through the HTTP API.

To renew after JWT expiry, the browser sends its refresh cookie to `POST /api/auth/refresh`.
API clients send `{ "refreshToken": "the-latest-issued-token" }`. Each success delivers a new
JWT and refresh token. API clients replace the previous refresh token immediately. A malformed
JSON token returns 400. Unknown, expired, revoked or reused tokens return 401 with
`auth.invalid_refresh_token`. A browser refresh rejected as invalid also expires both cookies.

`Jwt:ExpiryMinutes` remains the access-token lifetime. `Jwt:RefreshTokenExpiryDays` defaults
to 7 and accepts 1–90; existing local settings without this property use the default. Session
expiry is absolute: refreshing does not extend it, and users must log in again after expiry.
Session expiry is truncated to PostgreSQL's microsecond precision before persistence and
the initial response, so its value remains identical after database reads and rotation.

The session's current hash and revocation timestamp are EF concurrency tokens. A successful
rotation changes the hash and inserts token history atomically. Replaying an old token revokes
the entire session, including its latest refresh token. Concurrent refresh attempts also revoke
the session; clients must serialize refresh requests, including across tabs sharing a session.
Previously issued access JWTs remain valid until their expiry. Expired sessions may be
removed together with their cascading token history.

### Apply the refresh-token migration yourself

`AddRefreshTokens` is checked in with the EF migrations and model snapshot. Apply it through
the EF CLI; already-applied migrations are tracked in `__EFMigrationsHistory` and skipped.
No separate SQL export needs to be committed. If SQL is needed for review, generate it with
the [SQL generation command](#review-generated-sql).

Run from the repository root with a local `appsettings.json` whose database host is
`localhost` (created from `appsettings.example.json`):

```sh
dotnet tool restore
docker compose up -d --wait auth-db
dotnet ef database update --project src/Services/Auth/SmartLost.AuthService.Infrastructure --startup-project src/Services/Auth/SmartLost.AuthService.Infrastructure --context AuthDbContext -- --SettingsFile src/Services/Auth/SmartLost.AuthService.Api/appsettings.json
docker compose up --build
```

The database update command was not executed as part of this change.

## Quality and CI

Refresh-token unit tests use an isolated SQLite in-memory database to exercise hash storage,
rotation, absolute expiry, replay revocation, session isolation and a deterministic competing
database update. They also verify malformed requests and concurrency rollback. These tests
do not apply PostgreSQL migrations or establish PostgreSQL concurrency behavior; the production
schema and scripts use Npgsql/PostgreSQL.

The service uses the repository-wide .NET 10 SDK, nullable reference types, warnings as errors, and locked NuGet restore. Build and formatting checks run through the repository-level CI configuration.

Coverlet measures executable lines. CI exempts interface-only contracts without executable
code from the changed-file coverage requirement, regardless of their folder or filename.
Interfaces with implementations and files containing concrete types still require coverage.

`SmartLost.AuthService.UnitTests` exercises service behavior and API response paths with an isolated
SQLite in-memory HTTP database (including real local transactions), collecting Coverlet
coverage, including direct command validation and
HTTP error contracts, invariant identity normalization, atomic identity updates and duplicate
checks. Migration unit tests verify discovery, snapshot/model consistency, initial table/index
operations and PostgreSQL forward/idempotent/rollback SQL without connecting to a database,
plus startup without migration in both Development and Production. Configuration tests
verify JSON loading, CLI overrides and JWT validation at startup.
This includes generated migration/snapshot code
in Coverlet coverage; the existing coverage gates remain unchanged.
`SmartLost.AuthService.IntegrationTests` uses Testcontainers 4.16.0 to start a disposable
`postgres:16-alpine` instance. Its `Testing` environment configures EF Core's production
Npgsql provider with the container connection string and test-only JWT configuration. No local
appsettings file or existing Compose database is used. The fixture applies the checked-in EF
migrations to this test database, truncates all five application tables before each test and disposes the container
after the suite. There are no persistent volumes or fixed host ports.

The suite verifies migration application, register/login persistence and normalization,
atomic `EmailConfirmationTokens` + `auth.email.confirmation_requested` Outbox staging on
registration, post-commit Outbox worker email delivery with SMTP failure retry while leaving
`auth.user.created` untouched, safe `GET /api/auth/confirm-email` HTML rendering without
consuming tokens, `POST` consumption/replay/unknown handling, scoped EF seeding with real
password hashes, independent database connections with an active reader, HTTP duplicate
rejection, actual PostgreSQL unique-constraint mapping after competing preflight checks,
refresh rotation/replay revocation, expiry and concurrent refresh rollback.
It also verifies the Outbox and EmailConfirmation migrations, sanitized profile messages, rollback on failed
identity changes, competing identity versions and concurrent Outbox workers on PostgreSQL.
The concurrency test synchronizes two HTTP requests before their database saves, so both read
the same current token. Docker must be running; missing Docker fails the suite rather than
skipping it. Development database migrations remain an explicit developer operation.
See the [integration test guide](../tests/Auth/SmartLost.AuthService.IntegrationTests/README.md).
Its request factory and scoped data seeder provide reusable setup for future tests; test
DbContexts own their connections, and database assertions use fresh async DI scopes.
Run both suites from the repository root after restore and build:

```sh
dotnet test tests/Auth/SmartLost.AuthService.UnitTests/SmartLost.AuthService.UnitTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/unit/SmartLost.AuthService.UnitTests --collect:"XPlat Code Coverage" --settings coverage.runsettings
dotnet test tests/Auth/SmartLost.AuthService.IntegrationTests/SmartLost.AuthService.IntegrationTests.csproj --no-build --no-restore --configuration Release --logger trx --results-directory artifacts/tests/integration/SmartLost.AuthService.IntegrationTests
```

## Further reading

- [Root repository README](../README.md)
- [API request examples](../src/Services/Auth/SmartLost.AuthService.Api/AuthService.Api.http)
