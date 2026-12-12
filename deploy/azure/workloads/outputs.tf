output "website_url" {
  value = "https://${azurerm_container_app.frontend.ingress[0].fqdn}"
}
