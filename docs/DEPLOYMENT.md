# Azure staging releases

[Azure staging](../deploy/azure/README.md) runs on Azure Container Apps with
private PostgreSQL and a remote Terraform backend. GitHub Actions can deploy a
successful push to protected `main` after the staging setup below. Inference
uses the remote AI machine.

## What runs on main

1. [CI](../.github/workflows/ci.yml) runs the build-and-test jobs alongside the
   workflow and security scans and container builds. Both paths validate the same
   merge commit. CI exports the six SmartLost application images and three EF migration
   images in a single shared-layer archive with their validated image IDs. CI retains
   CycloneDX SBOMs with the container scan artifacts.
2. After `CI / Required` passes, the [staging workflow](../.github/workflows/deploy-staging.yml)
   checks the current `main` commit and uses the artifact from that same run.
   It checks the loaded image IDs and architecture and publishes to staging ACR two
   images at a time with a commit/run tag. Deployment uses the SHA-256 digests read from ACR.
3. The workflow previews the rollout with the existing [workload Terraform root](../deploy/azure/workloads/)
   and allows only application image updates. The private Auth, Listings and
   Matching migration jobs run concurrently against their own databases. The workflow copies
   each job's execution template and sets the release image. Jobs that require settings such
   as mounted volumes keep using their saved template with an updated image. The rollout
   checks that all three executions succeeded with the expected digests.
4. Terraform applies the reviewed plan. The workflow retries `/healthz` with an
   eight-second per-request timeout within a roughly three-minute readiness window.
   It then checks the public website, categories, listings and Auth endpoint and verifies
   the new revisions.
   A failed rollout attempts to restore the previous application images and the
   release still fails. Use backward-compatible migrations so both releases can
   run against the resulting schema.

Staging releases run one at a time. RabbitMQ and Redis use the digests recorded
in the existing workload state. Platform, service settings and stateful dependency
changes use the [manual Terraform procedure](../deploy/azure/README.md).

## Enable automatic staging releases

1. A repository admin selects **Settings → Environments → staging** and allows
   deployments only from the `main` branch. Keep `CI / Required` on protected
   `main`. See [GitHub setup](GITHUB_SETUP.md) and [GitHub environment settings](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments).
2. Azure Terraform creates the deployment identity and scopes its release access
   to staging ACR, the existing application and migration resources, and
   `workloads.tfstate`. After the GitHub branch restriction is configured,
   enable `github_staging_cd.enable_environment_federation` in the platform
   inputs and apply a plan that adds the GitHub `staging` trust. Supply both
   numeric GitHub IDs when the repository uses immutable OIDC subjects.
   [Staging identity inputs](../deploy/azure/README.md#prepare-the-github-deployment-identity) ·
   [Azure OIDC setup](https://learn.microsoft.com/en-us/azure/developer/github/connect-from-azure-openid-connect)
3. Add the following settings to the GitHub `staging` environment. In the
   Terraform input JSON, preserve the current workload configuration including
   SMTP. The workflow fills in the image digests and the CA file path.

| Kind | Name | Value |
| --- | --- | --- |
| Secret | `AZURE_CLIENT_ID` | Platform Terraform output `github_staging_client_id` |
| Secret | `AZURE_TENANT_ID` | Staging Azure directory ID |
| Secret | `AZURE_SUBSCRIPTION_ID` | Staging Azure subscription ID |
| Secret | `STAGING_TFVARS_JSON` | Existing workload input JSON with `images` and `postgresql_ca_bundle_path` removed |
| Secret | `STAGING_POSTGRESQL_CA_PEM` | Current Azure PostgreSQL CA bundle in PEM format |
| Variable | `TFSTATE_STORAGE_ACCOUNT` | The staging Terraform state storage account |
| Variable | `TFSTATE_CONTAINER` | The existing staging Terraform state container |

Database, SMTP and AI credentials are read from Key Vault by the existing Azure
runtime identities. The workflow authenticates to Azure via OIDC.

4. Set the repository Actions variable `DEPLOYMENTS_ENABLED=true`. Merge the
   workflow through the usual PR and CI checks. The next eligible push to
   `main` deploys after CI passes.

See the [Azure runbook](../deploy/azure/README.md#prepare-the-github-deployment-identity)
for platform inputs and plan commands. Production promotion and its approval
settings are a separate rollout.
