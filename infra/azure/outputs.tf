output "app_url" {
  description = "Public HTTPS address of the app."
  value       = "https://${azurerm_container_app.tally.ingress[0].fqdn}"
}

output "resource_group_name" {
  description = "Resource group holding everything this configuration creates."
  value       = azurerm_resource_group.tally.name
}

output "registry_name" {
  description = "Container registry name, for az acr build."
  value       = azurerm_container_registry.tally.name
}

output "registry_login_server" {
  description = "Container registry host name."
  value       = azurerm_container_registry.tally.login_server
}

output "application_insights_name" {
  description = "Application Insights resource that receives traces, metrics and logs."
  value       = azurerm_application_insights.tally.name
}
