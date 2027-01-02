# SmartLost Azure staging

The [platform Terraform root](platform/) provisions SmartLost's dedicated staging
infrastructure in Sweden Central. The Azure Blob state container is bootstrapped
separately so runs can share state and take a lock.

| Area | Staging configuration |
| --- | --- |
| Networking | VNet with separate delegated subnets for Container Apps and PostgreSQL, plus private PostgreSQL DNS |
| Compute and images | One Container Apps environment with a Consumption workload profile and an ACR registry with admin credentials disabled |
| Data | Private PostgreSQL 17 Flexible Server, B1ms, 32 GiB, seven-day backup retention, and separate Auth, Listings, and Matching databases |
| Secrets | Standard Key Vault using Azure RBAC and a default-deny network policy for the Container Apps subnet, approved operator IPs and supported trusted Azure services |

Terraform allows the `vector` extension on PostgreSQL. The database bootstrap
installs it for Matching before migrations. The PostgreSQL bootstrap password uses
an ephemeral input and a write-only provider argument.

## Plan staging from your Mac

Confirm the selected subscription allows Sweden Central and has an unused
Container Apps environment slot. Use the existing state container and grant the
operator **Storage Blob Data Contributor** on that container. Check actual
subscription benefits, especially the PostgreSQL and ACR allowances, before
selecting the tier and applying.

From the repository root, copy the examples once and fill in the state storage
account, subscription ID, and a globally unique name prefix. The resulting local
configuration files are ignored by Git.

```sh
cd deploy/azure/platform
cp staging.backend.hcl.example staging.backend.hcl
cp staging.tfvars.example staging.tfvars
```

Select the subscription in Azure CLI and use the same ID in `staging.tfvars`.
The backend uses the current Azure CLI login and Microsoft Entra authentication.
Commit the provider lock file to keep the provider selection reproducible.

Set `key_vault_operator_ipv4_cidrs` in the local inputs to the public IPv4
addresses or ranges approved for operator access to Key Vault. Operator access
also requires Key Vault RBAC. Before rolling out the firewall to existing staging,
verify a Container Apps workload can resolve its Key Vault references and that
the operator can still manage secrets from the approved network.

```sh
az account show --query '{Name:name, ID:id, State:state}' -o table
terraform init -backend-config=staging.backend.hcl
terraform fmt -check
terraform validate
```

Use the PostgreSQL bootstrap password from your password manager. This prompt uses
zsh on macOS and keeps the password out of the command history. Supply the same
password again when applying the reviewed plan. Increment the password version
in the staging inputs when rotating it.

```zsh
IFS= read -rs 'TF_VAR_postgresql_admin_password?PostgreSQL bootstrap password: '
printf '\n'
export TF_VAR_postgresql_admin_password
terraform plan -var-file=staging.tfvars -out=staging.tfplan
unset TF_VAR_postgresql_admin_password
```

## Before applying

Review the plan for the staging subscription and region. Register the providers
required by this configuration on that subscription. AzureRM automatic
registration is disabled so registration stays scoped to the services we use.

```sh
SUBSCRIPTION_ID=$(az account show --query id -o tsv)
for provider in Microsoft.App Microsoft.Network Microsoft.ContainerRegistry Microsoft.DBforPostgreSQL Microsoft.KeyVault; do
  az provider register --subscription "$SUBSCRIPTION_ID" --namespace "$provider" --wait || break
done
```

Once the plan and costs are approved, supply the bootstrap password again and run
`terraform apply staging.tfplan` from the platform directory. Keep saved plans
local. The outputs identify the registry, environment, vault, and PostgreSQL
endpoint for the workload release.

## Recover a partial apply

If PostgreSQL creation returns `RegionalAllocationFailed`, check
`terraform state list` and the server status in Azure. If the server was never
created, set `postgresql_zone` in your local `staging.tfvars` to an explicitly
supported zone in Sweden Central. Keep the existing state and generate a fresh
plan with the bootstrap password. When only PostgreSQL failed, expect five
additions for the server, extension allowlist and three databases. Review any
change or replacement of an existing resource before applying.

If B1ms capacity is unavailable across the staging region, set
`postgresql_location` to another region allowed by the subscription. Remove any
previous `postgresql_zone` override to let Azure select the zone in the new
region. After provisioning, set `postgresql_zone` to the zone Azure assigned.
The plan adds a database VNet, a delegated subnet and a link to the
existing private DNS zone. The server name includes the alternate region to
avoid Azure conflicts with an earlier creation attempt. The Container Apps
environment stays in its current region.

Check pricing and subscription allowances before changing `postgresql_sku_name`.
Azure's catalogue lists supported SKUs and zones. Capacity is confirmed at apply.
[Azure PostgreSQL capacity troubleshooting](https://learn.microsoft.com/en-us/azure/postgresql/troubleshoot/how-to-resolve-capacity-errors)

## Connect a cross-region database

With an alternate database region, set
`postgresql_cross_region_peering_enabled = true` in the local staging inputs
after approving traffic charges. The next plan adds one link in each direction
between the existing networks. Both networks use the existing private DNS zone.
Check that both links show `Connected`, then use a Container Apps job to resolve
the PostgreSQL hostname and run a TLS-verified query before deploying workloads.
[Global VNet peering pricing](https://azure.microsoft.com/en-us/pricing/details/virtual-network/)

Use full TLS hostname verification for database jobs. For Linux containers that
require an explicit trust bundle, use the published Azure PostgreSQL root CAs.
[Azure PostgreSQL TLS setup](https://learn.microsoft.com/en-us/azure/postgresql/security/security-tls-how-to-connect)

## Stage images and apply migrations

Use the [database role bootstrap](postgresql/bootstrap-roles.sql) through a
private Container Apps job on each service database. Supply the intended database
in `PGDATABASE`, the role names in `SMARTLOST_MIGRATOR_ROLE` and
`SMARTLOST_RUNTIME_ROLE`, and the corresponding SCRAM verifiers through
`SMARTLOST_MIGRATOR_VERIFIER` and `SMARTLOST_RUNTIME_VERIFIER`. The bootstrap
uses the administrator login to install `vector` in Matching and to give each
runtime role access to objects created by its own migrator. Matching's EF migration
reuses the installed extension without requesting Azure's extension-install privileges.

Store `staging-<service>-db-runtime` and `staging-<service>-db-migrator` in Key
Vault. A migration job uses its service's `ConnectionStrings__*Database` from the
migrator secret. Give its managed identity registry pull access and read access
to that one secret. Write the Azure PostgreSQL CA bundle to the path used by
`Root Certificate` before running the EF bundle with `SSL Mode=VerifyFull`.

Build the API, worker and frontend images for `linux/amd64`, including the three
API Dockerfiles' `migrations` targets. Scan them and push to ACR. Use the
published digests for manual migration jobs and wait for their executions to
succeed. Check `__EFMigrationsHistory` in each database before rolling out
workloads, and revoke runtime write privileges on that table after its first
migration.

## Deploy staging workloads

The [workload Terraform root](workloads/) reuses the platform and keeps its
state in `workloads.tfstate` in the same Blob container. It deploys the public
Angular/Nginx frontend, internal Auth, Listings and Matching APIs, internal
Listings photo access on port 8082, and the Auth identity and Listings outbox
workers. Matching calls the remote AI machine through the authenticated tunnel.
Only the frontend has public ingress.

RabbitMQ has internal TCP ingress and one replica with an Azure Files share.
The share's account denies other network traffic by default and allows the Container Apps
subnet and supported trusted Azure services. The subnet uses the Storage service
endpoint defined by the platform. Redis has
internal TCP ingress and uses one in-memory replica for caching and rate
limits. The frontend and HTTP-only APIs can scale to zero. Matching and
outbox workers run one replica by default. Enable [Matching scaling](#scale-matching-to-zero)
or [outbox scaling](#scale-outbox-workers-to-zero) to let them sleep when idle.

Run the database bootstrap and migrations first. Stage the service secrets
above along with `staging-rabbitmq-password`, `staging-redis-password` and
`staging-redis-connection`. The latter is a StackExchange.Redis connection string
with endpoint `smartlost-stg-redis:6379`, the same Redis password, and
`abortConnect=false`. Give the Terraform operator permission to grant the
workload identities access to individual secrets and ACR. Terraform references
Key Vault URLs for application secrets. The Azure Files SMB access key is held
in the restricted remote state.

Build and scan RabbitMQ from the [RabbitMQ Dockerfile](../kubernetes/images/rabbitmq/Dockerfile)
and Redis from the [Azure Redis Dockerfile](images/redis/Dockerfile). Fill in
[the staging inputs](workloads/staging.tfvars.example) with the scanned image
digests and the path to the Azure PostgreSQL CA bundle. From the repository root:

```sh
terraform -chdir=deploy/azure/workloads init \
  -backend-config=../platform/staging.backend.hcl -backend-config=key=workloads.tfstate
terraform -chdir=deploy/azure/workloads fmt -check
terraform -chdir=deploy/azure/workloads validate
terraform -chdir=deploy/azure/workloads plan -var-file=staging.tfvars -out=staging.tfplan
terraform -chdir=deploy/azure/workloads apply staging.tfplan
WEBSITE=$(terraform -chdir=deploy/azure/workloads output -raw website_url)
curl -fsS "$WEBSITE/healthz"
curl -fsS "$WEBSITE/api/categories"
```

Verify the webpage, browser-cookie registration and login, and a public listings
API read through the same URL.

## Start and stop staging for demos

Sign in to Azure CLI with the account that can start and stop SmartLost staging.
The script uses the subscription and environment in the existing local
`deploy/azure/workloads/staging.tfvars.json` file. It requires `az`, `jq` and
`curl`. Run these commands from the repository root.

```sh
./deploy/azure/staging-apps.sh start
./deploy/azure/staging-apps.sh status
./deploy/azure/staging-apps.sh stop
```

`start` starts RabbitMQ and Redis first, starts the APIs and workers, and
brings the frontend up last. It waits for the frontend and Listings API to
answer, then prints the website URL. `stop` takes the frontend down first and
stops RabbitMQ and Redis after the APIs and workers. A rerun skips apps already
in the requested state.

The site and background jobs pause while the apps are stopped. PostgreSQL,
the registry, storage and other infrastructure stay provisioned and can still
incur charges. RabbitMQ keeps its Azure Files data. Redis starts with an empty
cache and fresh rate-limit counters.

## Reduce idle Container Apps costs

In Cost Analysis, filter to Azure Container Apps and group by resource
and meter. Use the actual CPU and memory meters to compare idle and active
costs. The demo status command reports active revision health and replica
counts alongside each app's state. Investigate sustained replica counts
above the configured limit, even when the app reports Running. Azure can
briefly pre-warm extra replicas during maintenance.
[Container Apps billing](https://learn.microsoft.com/azure/container-apps/billing) ·
[Container Apps scaling](https://learn.microsoft.com/azure/container-apps/scale-app)

For low traffic, start with the [outbox](#scale-outbox-workers-to-zero) and
[Matching](#scale-matching-to-zero) wake-up rules. Keep the broker and Redis
running while validating those rules. Redis also holds rate-limit counters
used by the public APIs.

Once RabbitMQ has one healthy replica, intact durable storage, and a
verified restart, set `rabbitmq_small_profile = true` in the workload
inputs to try 0.25 vCPU and 0.5 GiB. Keep the same setting in GitHub's
`STAGING_TFVARS_JSON` after applying the operator plan. Verify queue
depth, memory use, broker alarms, and publishing and consumption before
keeping the smaller size. Restore the default profile if the broker
restarts, alarms, or falls behind. If the running replica's storage is
missing startup metadata, recover and verify the durable data before
rolling out another broker revision.
[RabbitMQ backups and recovery](https://www.rabbitmq.com/docs/backup)

## Scale outbox workers to zero

Azure polls PostgreSQL for work every 15 seconds when an outbox worker is
at zero replicas. It starts a worker when its query finds work and allows it
to scale back to zero after about 90 seconds of inactivity. Allow up to one
polling interval plus container startup time for new work. The queries cover
new and due outbox messages, active delivery claims, and pending Listings
catalog refreshes. The Auth publisher and email worker check their own message types.

1. After migrations, run [the scaler role bootstrap](postgresql/bootstrap-outbox-scaler.sql)
   from the private PostgreSQL job against `smartlost_auth` and `smartlost_listings`
   as `smartlost_admin`. Supply the corresponding role password's SCRAM verifier
   through `SMARTLOST_OUTBOX_SCALER_VERIFIER` for each database.
2. Store a PostgreSQL connection URI for each role in a Key Vault secret. Use the
   server's DNS hostname, a URL-encoded password and `sslmode=verify-full` in the
   URI. Use the credentials for `smartlost_auth_outbox_scaler` and
   `smartlost_listings_outbox_scaler`. These roles can read the columns needed by
   the scale queries.
3. Configure `outbox_scaler_secrets` in the [workload inputs](workloads/staging.tfvars.example)
   for Auth, Listings, or both. Review and apply the workload Terraform plan.
   Include the same setting in `STAGING_TFVARS_JSON` for subsequent image releases.
4. Verify that the configured workers reach zero replicas. Register a staging
   account to check that the Auth workers wake and send verification email, then
   publish a report and confirm it reaches Matching. Check the Container Apps
   system logs for PostgreSQL scaler errors.

## Scale Matching to zero

Matching can run zero or one replica when `matching_scaler_secrets` is set.
Azure polls both RabbitMQ queues (`smartlost.matching.draft-analysis` and
`smartlost.matching.listing-snapshots`) and Matching PostgreSQL every 15 seconds
at zero replicas. A message on either queue, a due database retry, or an internal
HTTP request wakes the app. Active claims keep the database rule active. Its
query also covers automatic suggestions and eligible lexical backfill.
The app can return to zero after about 90 seconds of inactivity. The first HTTP
call after scale-in can be slow or hit the Listings client's five-second timeout
while Matching starts.
[Azure Container Apps scaling](https://learn.microsoft.com/azure/container-apps/scale-app) ·
[KEDA RabbitMQ scaler](https://keda.sh/docs/2.21/scalers/rabbitmq-queue/) ·
[KEDA PostgreSQL scaler](https://keda.sh/docs/2.21/scalers/postgresql/)

1. After migrations, run [the Matching scaler role bootstrap](postgresql/bootstrap-matching-scaler.sql)
   from the private PostgreSQL job against `smartlost_matching` as `smartlost_admin`.
   Supply the dedicated role password's SCRAM verifier through
   `SMARTLOST_MATCHING_SCALER_VERIFIER`. The role can read only the work-state
   columns used by the trigger.
2. In staging Key Vault, create `staging-matching-postgresql-scaler` with the
   PostgreSQL URI for `smartlost_matching_scaler`. Use the server DNS name,
   a URL-encoded password and `sslmode=verify-full`. Create
   `staging-matching-rabbitmq-scaler` with the private AMQP connection URI
   `amqp://<broker-user>:<encoded-password>@<rabbitmq-fqdn>:5672/smartlost`.
   Get the full private hostname with `az containerapp show -g rg-smartlost-staging
   -n smartlost-stg-rabbitmq --query properties.configuration.ingress.fqdn -o tsv`.
   Use a broker account that can passively inspect both durable queues. The
   Listings publisher declares both queues before publishing, so it can fill
   them while Matching is asleep.
3. Set both secret names under `matching_scaler_secrets` in the
   [workload inputs](workloads/staging.tfvars.example). Review and apply the
   workload Terraform plan with the infrastructure operator identity.
   Include the same setting in GitHub's `STAGING_TFVARS_JSON` after applying
   so image-only releases preserve it.
4. Check **Metrics → Replica Count** and the Container Apps system logs for
   scaler errors. From zero, request draft photo analysis and publish a report
   in separate runs to exercise each broker queue. Then let a staged database
   retry become due with the queues empty and no HTTP traffic. Verify it wakes
   Matching and resumes processing. Check an internal request from zero as well.
   If a scaler fails to connect or activate, remove `matching_scaler_secrets`
   from both sets of workload inputs and reapply to restore one warm replica.

## Enable staging verification email

Use an authenticated SMTP relay with STARTTLS, typically on port 587, and
an address that the relay allows SmartLost to send from. In the staging Key
Vault, create `staging-smtp-username` and `staging-smtp-password` with the
provider's SMTP credentials. Gmail uses `smtp.gmail.com` on port 587 and Yahoo
Mail uses `smtp.mail.yahoo.com` on port 587. Use the mailbox address and an app
password for either provider.
[Key Vault secret setup](https://learn.microsoft.com/en-us/azure/key-vault/secrets/quick-create-portal) ·
[Gmail SMTP settings](https://support.google.com/mail/answer/7104828) ·
[Google app passwords](https://support.google.com/accounts/answer/185833) ·
[Yahoo SMTP settings](https://help.yahoo.com/kb/imap-settings-sln4075.html)

Set `smtp.host`, `smtp.port` and `smtp.from_address` in the
[workload inputs](workloads/staging.tfvars.example). Review and apply the workload
plan. It adds a private Auth worker in `Email` mode with its own identity and
secret access. It reuses Auth's runtime database, confirmation key and public
confirmation URL. The SMTP credentials enter the worker through Key Vault references.

Register with a mailbox you control or request a fresh verification link from
Profile. Follow the link and confirm the email on the staging site, then check
the verified badge. If delivery fails, inspect the Auth email worker logs
and outbox retry state.

## Prepare the GitHub deployment identity

Keep the identity inputs in the Git-ignored `platform/staging-cd.auto.tfvars.json`
so subsequent platform plans retain the identity and role assignments.

```json
{
  "github_staging_cd": {
    "repository": "<github-owner>/<github-repository>",
    "repository_owner_id": "<github-owner-id>",
    "repository_id": "<github-repository-id>",
    "state_container_id": "/subscriptions/<subscription-id>/resourceGroups/<state-resource-group>/providers/Microsoft.Storage/storageAccounts/<state-account>/blobServices/default/containers/<state-container>",
    "enable_environment_federation": false
  }
}
```

Use the platform plan and apply commands above to create the release identity and
its Azure role assignments. Use `terraform output -raw github_staging_client_id`
to retrieve the client ID. After a GitHub admin has restricted the `staging`
environment to `main`, set `enable_environment_federation` to `true`, review the
new platform plan and apply it. Apply outstanding Azure Files storage networking
changes through the workload Terraform root before enabling image-only releases.

For a repository using immutable GitHub OIDC subjects, provide both numeric IDs
in the platform inputs. GitHub lists them with the current repository name:

```sh
gh api repos/OWNER/REPOSITORY --jq '{owner_id: .owner.id, repository_id: .id}'
```

The credential uses
`repo:OWNER@OWNER-ID/REPO@REPO-ID:environment:staging`. Repositories
using the legacy subject format omit both IDs. For `AADSTS700213`,
compare the subject, issuer and audience in the `azure/login` log
with the staging identity's federated credential. Keep the GitHub environment
restricted to `main` when updating the Azure trust.
[GitHub OIDC subject formats](https://docs.github.com/en/actions/reference/security/oidc#immutable-subject-claims) ·
[Microsoft Entra subject matching](https://learn.microsoft.com/en-us/entra/identity-platform/reference-breaking-changes)

[Release and GitHub Actions activation requirements](../../docs/DEPLOYMENT.md)
