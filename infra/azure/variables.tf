variable "subscription_id" {
  description = "Azure subscription to deploy into."
  type        = string
}

variable "location" {
  description = "Azure region for every resource."
  type        = string
  default     = "westus3"
}

variable "name" {
  description = "Short prefix for resource names. A random suffix is added because the registry and database names must be unique across Azure."
  type        = string
  default     = "tally"

  validation {
    condition     = can(regex("^[a-z][a-z0-9]{1,11}$", var.name))
    error_message = "Use 2 to 12 lowercase letters and digits, starting with a letter."
  }
}

variable "image_tag" {
  description = "Tag of the tally image in the registry this configuration creates. Needed for a full apply, not for the bootstrap step that creates the registry."
  type        = string
  default     = null
}

variable "postgres_sku" {
  description = "PostgreSQL Flexible Server compute size."
  type        = string
  default     = "B_Standard_B1ms"
}

variable "min_replicas" {
  description = "Fewest app replicas. 0 lets the app scale to zero when idle, at the cost of a slow first request."
  type        = number
  default     = 0
}

variable "max_replicas" {
  description = "Most app replicas."
  type        = number
  default     = 2
}

variable "seed_demo_data" {
  description = "Create the two demo users and sample claims on an empty database. Their password is public in the repository, so leave this off for anything but a throwaway demo."
  type        = bool
  default     = false
}

variable "enable_api_docs" {
  description = "Serve the interactive API reference at /scalar."
  type        = bool
  default     = false
}
