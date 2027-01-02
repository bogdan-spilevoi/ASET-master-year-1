variable "github_staging_cd" {
  description = "Prepare staging CD access, then enable federation after the GitHub staging environment is restricted to main."
  type = object({
    repository                    = string
    repository_owner_id           = optional(string)
    repository_id                 = optional(string)
    state_container_id            = string
    enable_environment_federation = optional(bool, false)
  })
  default = null

  validation {
    condition = var.github_staging_cd == null ? true : (
      can(regex("^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", var.github_staging_cd.repository)) &&
      can(regex("^/subscriptions/[^/]+/resourceGroups/[^/]+/providers/Microsoft.Storage/storageAccounts/[^/]+/blobServices/default/containers/[^/]+$", var.github_staging_cd.state_container_id)) &&
      (
        (var.github_staging_cd.repository_owner_id == null && var.github_staging_cd.repository_id == null) ||
        (can(regex("^[1-9][0-9]*$", var.github_staging_cd.repository_owner_id)) &&
        can(regex("^[1-9][0-9]*$", var.github_staging_cd.repository_id)))
      )
    )
    error_message = "Use an owner/repository name, the staging state container resource ID, and both numeric GitHub IDs when using immutable subjects."
  }
}

locals {
  github_staging_cd = var.github_staging_cd == null ? {} : { staging = var.github_staging_cd }
  github_staging_oidc_repository = {
    for name, config in local.github_staging_cd : name => config.repository_owner_id == null ? config.repository : format(
      "%s@%s/%s@%s",
      split("/", config.repository)[0], config.repository_owner_id,
      split("/", config.repository)[1], config.repository_id
    )
  }
  github_staging_targets = {
    web              = "containerApps/smartlost-stg-web"
    auth             = "containerApps/smartlost-stg-auth"
    auth_outbox      = "containerApps/smartlost-stg-auth-outbox"
    auth_email       = "containerApps/smartlost-stg-auth-email"
    listings         = "containerApps/smartlost-stg-listings"
    photos           = "containerApps/smartlost-stg-photos"
    listings_outbox  = "containerApps/smartlost-stg-listings-outbox"
    matching         = "containerApps/smartlost-stg-matching"
    auth_migrate     = "jobs/smartlost-stg-auth-migrate"
    listings_migrate = "jobs/smartlost-stg-listings-migrate"
    matching_migrate = "jobs/smartlost-stg-matching-migrate"
    environment      = "managedEnvironments/${azurerm_container_app_environment.staging.name}"
  }
  github_staging_runtime_identities = toset([
    "frontend", "auth-api", "auth-worker", "auth-email", "listings-api", "listings-photo",
    "listings-worker", "matching-api", "auth-migrate", "listings-migrate", "matching-migrate"
  ])
}

resource "azurerm_user_assigned_identity" "github_staging" {
  for_each = local.github_staging_cd

  name                = "id-smartlost-stg-github"
  location            = azurerm_resource_group.staging.location
  resource_group_name = azurerm_resource_group.staging.name
  tags                = local.tags
}

resource "azurerm_federated_identity_credential" "github_staging" {
  for_each = { for name, config in local.github_staging_cd : name => config if config.enable_environment_federation }

  name                      = "github-staging"
  user_assigned_identity_id = azurerm_user_assigned_identity.github_staging[each.key].id
  audience                  = ["api://AzureADTokenExchange"]
  issuer                    = "https://token.actions.githubusercontent.com"
  subject                   = "repo:${local.github_staging_oidc_repository[each.key]}:environment:staging"
}

resource "azurerm_role_definition" "github_staging_release" {
  for_each = local.github_staging_cd

  name              = "SmartLost staging workload release"
  scope             = azurerm_resource_group.staging.id
  assignable_scopes = [azurerm_resource_group.staging.id]

  permissions {
    actions = [
      "Microsoft.App/containerApps/read",
      "Microsoft.App/containerApps/write",
      "Microsoft.App/containerApps/listSecrets/action",
      "Microsoft.App/containerApps/revisions/read",
      "Microsoft.App/jobs/read",
      "Microsoft.App/jobs/write",
      "Microsoft.App/jobs/listSecrets/action",
      "Microsoft.App/jobs/start/action",
      "Microsoft.App/jobs/executions/read",
      "Microsoft.App/managedEnvironments/join/action",
    ]
  }
}

resource "azurerm_role_definition" "github_staging_state" {
  for_each = local.github_staging_cd

  name              = "SmartLost staging workload state"
  scope             = split("/providers/", each.value.state_container_id)[0]
  assignable_scopes = [split("/providers/", each.value.state_container_id)[0]]

  permissions {
    actions = ["Microsoft.Storage/storageAccounts/blobServices/containers/read"]
    data_actions = [
      "Microsoft.Storage/storageAccounts/blobServices/containers/blobs/read",
      "Microsoft.Storage/storageAccounts/blobServices/containers/blobs/write",
    ]
  }
}

resource "azurerm_role_assignment" "github_staging_read" {
  for_each = local.github_staging_cd

  scope                            = azurerm_resource_group.staging.id
  role_definition_name             = "Reader"
  principal_id                     = azurerm_user_assigned_identity.github_staging[each.key].principal_id
  principal_type                   = "ServicePrincipal"
  skip_service_principal_aad_check = true
}

resource "azurerm_role_assignment" "github_staging_registry" {
  for_each = local.github_staging_cd

  scope                            = azurerm_container_registry.staging.id
  role_definition_name             = "AcrPush"
  principal_id                     = azurerm_user_assigned_identity.github_staging[each.key].principal_id
  principal_type                   = "ServicePrincipal"
  skip_service_principal_aad_check = true
}

resource "azurerm_role_assignment" "github_staging_state" {
  for_each = local.github_staging_cd

  scope                            = each.value.state_container_id
  role_definition_id               = azurerm_role_definition.github_staging_state[each.key].role_definition_resource_id
  principal_id                     = azurerm_user_assigned_identity.github_staging[each.key].principal_id
  principal_type                   = "ServicePrincipal"
  skip_service_principal_aad_check = true
  condition_version                = "2.0"
  condition                        = <<-CONDITION
    (
      !(
        ActionMatches{'Microsoft.Storage/storageAccounts/blobServices/containers/blobs/write'}
        OR
        (
          ActionMatches{'Microsoft.Storage/storageAccounts/blobServices/containers/blobs/read'}
          AND !(SubOperationMatches{'Blob.List'})
        )
      )
      OR @Resource[Microsoft.Storage/storageAccounts/blobServices/containers/blobs:path] StringEquals 'workloads.tfstate'
    )
  CONDITION
}

resource "azurerm_role_assignment" "github_staging_release" {
  for_each = var.github_staging_cd == null ? {} : local.github_staging_targets

  scope                            = "${azurerm_resource_group.staging.id}/providers/Microsoft.App/${each.value}"
  role_definition_id               = azurerm_role_definition.github_staging_release["staging"].role_definition_resource_id
  principal_id                     = azurerm_user_assigned_identity.github_staging["staging"].principal_id
  principal_type                   = "ServicePrincipal"
  skip_service_principal_aad_check = true
}

resource "azurerm_role_assignment" "github_staging_runtime_identity" {
  for_each = var.github_staging_cd == null ? toset([]) : local.github_staging_runtime_identities

  scope                            = "${azurerm_resource_group.staging.id}/providers/Microsoft.ManagedIdentity/userAssignedIdentities/id-smartlost-stg-${each.key}"
  role_definition_name             = "Managed Identity Operator"
  principal_id                     = azurerm_user_assigned_identity.github_staging["staging"].principal_id
  principal_type                   = "ServicePrincipal"
  skip_service_principal_aad_check = true
}

output "github_staging_client_id" {
  value = try(azurerm_user_assigned_identity.github_staging["staging"].client_id, null)
}
