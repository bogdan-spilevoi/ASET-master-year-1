locals {
  postgresql_location       = coalesce(var.postgresql_location, azurerm_resource_group.staging.location)
  postgresql_separate_vnet  = local.postgresql_location != azurerm_resource_group.staging.location
  postgresql_enable_peering = local.postgresql_separate_vnet && var.postgresql_cross_region_peering_enabled
}

resource "azurerm_virtual_network" "staging" {
  name                = "vnet-${local.staging_name}"
  resource_group_name = azurerm_resource_group.staging.name
  location            = azurerm_resource_group.staging.location
  address_space       = ["10.24.0.0/16"]
  tags                = local.tags
}

resource "azurerm_subnet" "container_apps" {
  name                 = "container-apps"
  resource_group_name  = azurerm_resource_group.staging.name
  virtual_network_name = azurerm_virtual_network.staging.name
  address_prefixes     = ["10.24.0.0/24"]
  service_endpoints    = ["Microsoft.KeyVault", "Microsoft.Storage"]

  delegation {
    name = "container-apps"

    service_delegation {
      name    = "Microsoft.App/environments"
      actions = ["Microsoft.Network/virtualNetworks/subnets/join/action"]
    }
  }
}

resource "azurerm_subnet" "postgresql" {
  name                 = "postgresql"
  resource_group_name  = azurerm_resource_group.staging.name
  virtual_network_name = azurerm_virtual_network.staging.name
  address_prefixes     = ["10.24.1.0/26"]

  delegation {
    name = "postgresql"

    service_delegation {
      name    = "Microsoft.DBforPostgreSQL/flexibleServers"
      actions = ["Microsoft.Network/virtualNetworks/subnets/join/action"]
    }
  }
}

resource "azurerm_private_dns_zone" "postgresql" {
  name                = "${local.staging_name}.private.postgres.database.azure.com"
  resource_group_name = azurerm_resource_group.staging.name
  tags                = local.tags
}

resource "azurerm_private_dns_zone_virtual_network_link" "postgresql" {
  name                  = "postgresql-${local.staging_name}"
  resource_group_name   = azurerm_resource_group.staging.name
  private_dns_zone_name = azurerm_private_dns_zone.postgresql.name
  virtual_network_id    = azurerm_virtual_network.staging.id
  registration_enabled  = false
  tags                  = local.tags
}

resource "azurerm_virtual_network" "postgresql" {
  count = local.postgresql_separate_vnet ? 1 : 0

  name                = "vnet-${local.staging_name}-postgresql-${local.postgresql_location}"
  resource_group_name = azurerm_resource_group.staging.name
  location            = local.postgresql_location
  address_space       = ["10.25.0.0/24"]
  tags                = local.tags
}

resource "azurerm_subnet" "postgresql_remote" {
  count = local.postgresql_separate_vnet ? 1 : 0

  name                 = "postgresql"
  resource_group_name  = azurerm_resource_group.staging.name
  virtual_network_name = azurerm_virtual_network.postgresql[0].name
  address_prefixes     = ["10.25.0.0/26"]
  service_endpoints    = ["Microsoft.Storage"]

  delegation {
    name = "postgresql"

    service_delegation {
      name    = "Microsoft.DBforPostgreSQL/flexibleServers"
      actions = ["Microsoft.Network/virtualNetworks/subnets/join/action"]
    }
  }
}

resource "azurerm_private_dns_zone_virtual_network_link" "postgresql_remote" {
  count = local.postgresql_separate_vnet ? 1 : 0

  name                  = "postgresql-${local.staging_name}-${local.postgresql_location}"
  resource_group_name   = azurerm_resource_group.staging.name
  private_dns_zone_name = azurerm_private_dns_zone.postgresql.name
  virtual_network_id    = azurerm_virtual_network.postgresql[0].id
  registration_enabled  = false
  tags                  = local.tags
}

resource "azurerm_virtual_network_peering" "container_apps_to_postgresql" {
  count = local.postgresql_enable_peering ? 1 : 0

  name                         = "container-apps-to-postgresql"
  resource_group_name          = azurerm_resource_group.staging.name
  virtual_network_name         = azurerm_virtual_network.staging.name
  remote_virtual_network_id    = azurerm_virtual_network.postgresql[0].id
  allow_virtual_network_access = true
  allow_forwarded_traffic      = false
  allow_gateway_transit        = false
  use_remote_gateways          = false
}

resource "azurerm_virtual_network_peering" "postgresql_to_container_apps" {
  count = local.postgresql_enable_peering ? 1 : 0

  name                         = "postgresql-to-container-apps"
  resource_group_name          = azurerm_resource_group.staging.name
  virtual_network_name         = azurerm_virtual_network.postgresql[0].name
  remote_virtual_network_id    = azurerm_virtual_network.staging.id
  allow_virtual_network_access = true
  allow_forwarded_traffic      = false
  allow_gateway_transit        = false
  use_remote_gateways          = false

  # Azure serializes peering writes that involve the same networks.
  depends_on = [azurerm_virtual_network_peering.container_apps_to_postgresql]
}
