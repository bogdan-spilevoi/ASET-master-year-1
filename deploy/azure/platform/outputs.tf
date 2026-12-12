output "resource_group_name" {
  value = azurerm_resource_group.staging.name
}

output "location" {
  value = azurerm_resource_group.staging.location
}

output "registry_login_server" {
  value = azurerm_container_registry.staging.login_server
}

output "container_apps_environment_id" {
  value = azurerm_container_app_environment.staging.id
}

output "key_vault_uri" {
  value = azurerm_key_vault.staging.vault_uri
}

output "postgresql_server_fqdn" {
  value = azurerm_postgresql_flexible_server.staging.fqdn
}

output "postgresql_server_name" {
  value = azurerm_postgresql_flexible_server.staging.name
}

output "postgresql_location" {
  value = azurerm_postgresql_flexible_server.staging.location
}

output "database_names" {
  value = { for service, database in azurerm_postgresql_flexible_server_database.service : service => database.name }
}
