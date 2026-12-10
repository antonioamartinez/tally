# Container logs (the app's JSON console output) go to Log Analytics through the environment.
resource "azurerm_log_analytics_workspace" "tally" {
  name                = "log-${local.name}"
  location            = azurerm_resource_group.tally.location
  resource_group_name = azurerm_resource_group.tally.name
  sku                 = "PerGB2018"
  retention_in_days   = 30
}

# Traces, metrics and OTLP logs reach Application Insights through the collector sidecar in app.tf.
resource "azurerm_application_insights" "tally" {
  name                = "appi-${local.name}"
  location            = azurerm_resource_group.tally.location
  resource_group_name = azurerm_resource_group.tally.name
  workspace_id        = azurerm_log_analytics_workspace.tally.id
  application_type    = "web"
}
