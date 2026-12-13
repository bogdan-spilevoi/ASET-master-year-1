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
  features {
    key_vault {
      purge_soft_delete_on_destroy = false
    }
  }

  subscription_id                 = var.subscription_id
  resource_provider_registrations = "none"
}

data "azurerm_client_config" "current" {}

locals {
  staging_name = "${var.name_prefix}-stg"
  tags         = { project = "smartlost", environment = "staging" }
}

resource "azurerm_resource_group" "staging" {
  name     = "rg-smartlost-staging"
  location = "swedencentral"
  tags     = local.tags
}

resource "azurerm_container_registry" "staging" {
  name                = "${var.name_prefix}stg"
  resource_group_name = azurerm_resource_group.staging.name
  location            = azurerm_resource_group.staging.location
  sku                 = var.registry_sku
  admin_enabled       = false
  tags                = local.tags
}

resource "azurerm_container_app_environment" "staging" {
  name                     = "cae-${local.staging_name}"
  resource_group_name      = azurerm_resource_group.staging.name
  location                 = azurerm_resource_group.staging.location
  infrastructure_subnet_id = azurerm_subnet.container_apps.id
  logs_destination         = "azure-monitor"
  tags                     = local.tags

  workload_profile {
    name                  = "Consumption"
    workload_profile_type = "Consumption"
  }
}

resource "azurerm_key_vault" "staging" {
  name                       = "kv-${local.staging_name}"
  resource_group_name        = azurerm_resource_group.staging.name
  location                   = azurerm_resource_group.staging.location
  tenant_id                  = data.azurerm_client_config.current.tenant_id
  sku_name                   = "standard"
  rbac_authorization_enabled = true
  soft_delete_retention_days = 7
  tags                       = local.tags

  network_acls {
    default_action             = "Deny"
    bypass                     = "AzureServices"
    ip_rules                   = var.key_vault_operator_ipv4_cidrs
    virtual_network_subnet_ids = [azurerm_subnet.container_apps.id]
  }
}
