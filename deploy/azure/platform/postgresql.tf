resource "azurerm_postgresql_flexible_server" "staging" {
  name                              = local.postgresql_separate_vnet ? "psql-${local.staging_name}-${local.postgresql_location}" : "psql-${local.staging_name}"
  resource_group_name               = azurerm_resource_group.staging.name
  location                          = local.postgresql_location
  version                           = "17"
  sku_name                          = var.postgresql_sku_name
  zone                              = var.postgresql_zone
  storage_mb                        = 32768
  backup_retention_days             = 7
  delegated_subnet_id               = local.postgresql_separate_vnet ? azurerm_subnet.postgresql_remote[0].id : azurerm_subnet.postgresql.id
  private_dns_zone_id               = azurerm_private_dns_zone.postgresql.id
  public_network_access_enabled     = false
  administrator_login               = "smartlost_admin"
  administrator_password_wo         = var.postgresql_admin_password
  administrator_password_wo_version = var.postgresql_admin_password_version
  tags                              = local.tags

  # PostgreSQL creation requires the DNS zone to be linked to the delegated subnet's network.
  depends_on = [
    azurerm_private_dns_zone_virtual_network_link.postgresql,
    azurerm_private_dns_zone_virtual_network_link.postgresql_remote,
  ]
}

resource "azurerm_postgresql_flexible_server_configuration" "extensions" {
  name      = "azure.extensions"
  server_id = azurerm_postgresql_flexible_server.staging.id
  value     = "VECTOR"
}

resource "azurerm_postgresql_flexible_server_database" "service" {
  for_each = toset(["auth", "listings", "matching"])

  name      = "smartlost_${each.key}"
  server_id = azurerm_postgresql_flexible_server.staging.id
  charset   = "UTF8"
  collation = "en_US.utf8"
}
