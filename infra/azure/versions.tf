terraform {
  # 1.10 is the oldest Terraform the configuration is written for; OpenTofu 1.8 and later also run it.
  required_version = ">= 1.10"

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 5.0"
    }
    random = {
      source  = "hashicorp/random"
      version = "~> 3.6"
    }
  }

  # State is local by default. It holds the database password and the JWT signing key, so for
  # anything you keep, move it to a remote backend such as an Azure storage account (see README).
}

provider "azurerm" {
  features {}

  subscription_id = var.subscription_id

  # azurerm 5 registers no resource providers by default. These are the ones this configuration uses.
  resource_providers_to_register = [
    "Microsoft.App",
    "Microsoft.ContainerRegistry",
    "Microsoft.DBforPostgreSQL",
    "Microsoft.Insights",
    "Microsoft.ManagedIdentity",
    "Microsoft.Network",
    "Microsoft.OperationalInsights",
  ]
}
