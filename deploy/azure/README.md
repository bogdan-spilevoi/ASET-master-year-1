# SmartLost Azure staging

The [platform Terraform root](platform/) provisions SmartLost's dedicated staging
infrastructure in Sweden Central. The Azure Blob state container is bootstrapped
separately so runs can share state and take a lock.

| Area | Staging configuration |
| --- | --- |
| Networking | VNet with separate delegated subnets for Container Apps and PostgreSQL, plus private PostgreSQL DNS |
| Compute and images | One Container Apps environment with a Consumption workload profile and an ACR registry with admin credentials disabled |
| Data | Private PostgreSQL 17 Flexible Server, B1ms, 32 GiB, seven-day backup retention, and separate Auth, Listings, and Matching databases |
| Secrets | Standard Azure Key Vault using Azure RBAC |

Terraform allows the `vector` extension on PostgreSQL. Matching installs it in its
database through the existing migration. The PostgreSQL bootstrap password uses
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

## After the platform

Deploy the same-origin Angular/Nginx frontend, internal Auth, Listings and Matching
APIs, and the continuous workers in a subsequent workload step. Provision private
RabbitMQ and Redis connectivity, seed Key Vault with real values, publish the
scanned images, and run migrations from within the Azure network. Matching will
continue to use the remote AI machine through the authenticated tunnel.

The platform adds infrastructure and service databases. The service communication
diagrams describe the runtime interactions, which begin with the workload rollout.
[Release and GitHub Actions activation requirements](../../docs/DEPLOYMENT.md)
