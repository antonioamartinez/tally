# One virtual network: the Container Apps environment in one subnet and PostgreSQL in another,
# so the database has no public endpoint and is reachable only from the app.
resource "azurerm_virtual_network" "tally" {
  name                = "vnet-${local.name}"
  location            = azurerm_resource_group.tally.location
  resource_group_name = azurerm_resource_group.tally.name
  address_space       = ["10.40.0.0/16"]
}

resource "azurerm_subnet" "apps" {
  name                 = "snet-apps"
  resource_group_name  = azurerm_resource_group.tally.name
  virtual_network_name = azurerm_virtual_network.tally.name
  address_prefixes     = ["10.40.0.0/24"]

  # A workload profiles environment needs its subnet delegated to Container Apps.
  delegation {
    name = "container-apps"

    service_delegation {
      name    = "Microsoft.App/environments"
      actions = ["Microsoft.Network/virtualNetworks/subnets/join/action"]
    }
  }
}

resource "azurerm_subnet" "database" {
  name                 = "snet-database"
  resource_group_name  = azurerm_resource_group.tally.name
  virtual_network_name = azurerm_virtual_network.tally.name
  address_prefixes     = ["10.40.1.0/24"]

  delegation {
    name = "postgres"

    service_delegation {
      name    = "Microsoft.DBforPostgreSQL/flexibleServers"
      actions = ["Microsoft.Network/virtualNetworks/subnets/join/action"]
    }
  }
}

# A server with private access resolves its name through a private DNS zone linked to the network.
resource "azurerm_private_dns_zone" "postgres" {
  name                = "${local.name}.private.postgres.database.azure.com"
  resource_group_name = azurerm_resource_group.tally.name
}

resource "azurerm_private_dns_zone_virtual_network_link" "postgres" {
  name                  = "postgres"
  resource_group_name   = azurerm_resource_group.tally.name
  private_dns_zone_name = azurerm_private_dns_zone.postgres.name
  virtual_network_id    = azurerm_virtual_network.tally.id
}
