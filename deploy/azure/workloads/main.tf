terraform {
  required_version = ">= 1.11, < 2.0"

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 4.0"
    }
  }

  backend "azurerm" {
    use_azuread_auth = true
  }
}

provider "azurerm" {
  features {}

  subscription_id                 = var.subscription_id
  resource_provider_registrations = "none"
}

data "azurerm_resource_group" "staging" {
  name = "rg-smartlost-staging"
}

data "azurerm_container_app_environment" "staging" {
  name                = var.environment_name
  resource_group_name = data.azurerm_resource_group.staging.name
}

data "azurerm_container_registry" "staging" {
  name                = var.registry_name
  resource_group_name = data.azurerm_resource_group.staging.name
}

data "azurerm_key_vault" "staging" {
  name                = var.vault_name
  resource_group_name = data.azurerm_resource_group.staging.name
}

locals {
  tags        = { project = "smartlost", environment = "staging" }
  domain      = data.azurerm_container_app_environment.staging.default_domain
  website_url = "https://smartlost-stg-web.${local.domain}"
  private_urls = {
    auth-api       = "https://smartlost-stg-auth.internal.${local.domain}"
    listings-api   = "https://smartlost-stg-listings.internal.${local.domain}"
    listings-photo = "https://smartlost-stg-photos.internal.${local.domain}"
    matching-api   = "https://smartlost-stg-matching.internal.${local.domain}"
  }
  vault_uri = trimsuffix(data.azurerm_key_vault.staging.vault_uri, "/")

  secret_scopes = merge(
    merge([
      for app, secrets in local.secret_environment : {
        for secret_name in toset(values(secrets)) : "${app}/${secret_name}" => {
          app    = app
          secret = secret_name
        }
      }
    ]...),
    {
      for app, rule in local.outbox_scaling : "${app}/${rule.secret_name}" => {
        app    = app
        secret = rule.secret_name
      }
    },
    {
      for secret_name in toset(values(local.matching_scaler_secrets)) : "matching-api/${secret_name}" => {
        app    = "matching-api"
        secret = secret_name
      }
    }
  )
}

resource "azurerm_user_assigned_identity" "pull" {
  for_each = local.secret_environment

  name                = "id-smartlost-stg-${each.key}"
  resource_group_name = data.azurerm_resource_group.staging.name
  location            = data.azurerm_resource_group.staging.location
  tags                = local.tags
}

resource "azurerm_role_assignment" "registry" {
  for_each = azurerm_user_assigned_identity.pull

  scope                            = data.azurerm_container_registry.staging.id
  role_definition_name             = "AcrPull"
  principal_id                     = each.value.principal_id
  principal_type                   = "ServicePrincipal"
  skip_service_principal_aad_check = true
}

resource "azurerm_role_assignment" "secret" {
  for_each = local.secret_scopes

  scope                            = "${data.azurerm_key_vault.staging.id}/secrets/${each.value.secret}"
  role_definition_name             = "Key Vault Secrets User"
  principal_id                     = azurerm_user_assigned_identity.pull[each.value.app].principal_id
  principal_type                   = "ServicePrincipal"
  skip_service_principal_aad_check = true
}
