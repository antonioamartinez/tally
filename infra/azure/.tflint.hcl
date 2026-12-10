config {
  call_module_type = "none"
}

plugin "terraform" {
  enabled = true
  preset  = "recommended"
}

plugin "azurerm" {
  enabled = true
  version = "0.33.0"
  source  = "github.com/terraform-linters/tflint-ruleset-azurerm"
}

# This configuration is a demo environment meant to be torn down with terraform destroy, and
# prevent_destroy can't be switched by a variable, so the rule is off. Turn it on, and add
# prevent_destroy to the database resources, for an environment whose data matters.
rule "azurerm_resources_missing_prevent_destroy" {
  enabled = false
}
