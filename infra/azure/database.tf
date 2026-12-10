# Alphanumeric only, so it can go into a connection string without quoting. Azure requires three
# of the four character kinds, so make sure upper, lower and digits all appear.
resource "random_password" "postgres" {
  length      = 32
  special     = false
  min_upper   = 1
  min_lower   = 1
  min_numeric = 1
}

resource "azurerm_postgresql_flexible_server" "tally" {
  name                          = "psql-${local.name}"
  location                      = azurerm_resource_group.tally.location
  resource_group_name           = azurerm_resource_group.tally.name
  version                       = "18"
  sku_name                      = var.postgres_sku
  storage_mb                    = 32768
  backup_retention_days         = 7
  delegated_subnet_id           = azurerm_subnet.database.id
  private_dns_zone_id           = azurerm_private_dns_zone.postgres.id
  public_network_access_enabled = false
  administrator_login           = "tallyadmin"
  administrator_password        = random_password.postgres.result

  # Azure picks an availability zone when none is given; don't fight it on later plans.
  lifecycle {
    ignore_changes = [zone]
  }

  depends_on = [azurerm_private_dns_zone_virtual_network_link.postgres]
}

resource "azurerm_postgresql_flexible_server_database" "tally" {
  name      = "tally"
  server_id = azurerm_postgresql_flexible_server.tally.id
  charset   = "UTF8"
  collation = "en_US.utf8"
}

locals {
  # VerifyFull checks the server certificate and host name. The app uses the admin login; see README.
  database_connection_string = join(";", [
    "Host=${azurerm_postgresql_flexible_server.tally.fqdn}",
    "Database=${azurerm_postgresql_flexible_server_database.tally.name}",
    "Username=${azurerm_postgresql_flexible_server.tally.administrator_login}",
    "Password=${random_password.postgres.result}",
    "SSL Mode=VerifyFull",
  ])
}
