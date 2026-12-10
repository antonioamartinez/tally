resource "random_string" "suffix" {
  length  = 5
  lower   = true
  numeric = true
  upper   = false
  special = false
}

locals {
  name = "${var.name}-${random_string.suffix.result}"
}

resource "azurerm_resource_group" "tally" {
  name     = "rg-${local.name}"
  location = var.location
}
