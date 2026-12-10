resource "azurerm_container_registry" "tally" {
  name                = "cr${replace(local.name, "-", "")}"
  location            = azurerm_resource_group.tally.location
  resource_group_name = azurerm_resource_group.tally.name
  sku                 = "Basic"
  admin_enabled       = false
}

# The app pulls its image with this identity, so no registry password exists anywhere.
resource "azurerm_user_assigned_identity" "app" {
  name                = "id-${local.name}"
  location            = azurerm_resource_group.tally.location
  resource_group_name = azurerm_resource_group.tally.name
}

resource "azurerm_role_assignment" "app_acr_pull" {
  scope                = azurerm_container_registry.tally.id
  role_definition_name = "AcrPull"
  principal_id         = azurerm_user_assigned_identity.app.principal_id
}
