variable "subscription_id" {
  description = "Azure subscription ID for the SmartLost staging platform."
  type        = string
}

variable "name_prefix" {
  description = "Short unique project prefix used for globally named Azure resources."
  type        = string

  validation {
    condition     = can(regex("^[a-z][a-z0-9]{2,15}$", var.name_prefix))
    error_message = "Use 3 to 16 lowercase letters and digits, starting with a letter."
  }
}

variable "registry_sku" {
  description = "ACR tier selected after checking the subscription's free-service allowance."
  type        = string
  default     = "Standard"

  validation {
    condition     = contains(["Basic", "Standard"], var.registry_sku)
    error_message = "Use Basic or Standard for staging."
  }
}

variable "key_vault_operator_ipv4_cidrs" {
  description = "Public IPv4 addresses or CIDR ranges approved for operator access to the staging Key Vault."
  type        = set(string)
  default     = []

  validation {
    condition = alltrue([
      for range in var.key_vault_operator_ipv4_cidrs :
      can(cidrnetmask(strcontains(range, "/") ? range : "${range}/32")) &&
      try(tonumber(split("/", range)[1]) > 0, !strcontains(range, "/"))
    ])
    error_message = "Use an IPv4 address or IPv4 CIDR range narrower than /0."
  }
}

variable "postgresql_sku_name" {
  description = "AzureRM compute tier and SKU for the staging PostgreSQL server."
  type        = string
  default     = "B_Standard_B1ms"
}

variable "postgresql_location" {
  description = "Optional alternate Azure region for PostgreSQL when the staging region has insufficient capacity."
  type        = string
  default     = null
}

variable "postgresql_cross_region_peering_enabled" {
  description = "Enable traffic-metered peering between the Container Apps and PostgreSQL networks."
  type        = bool
  default     = false
}

variable "postgresql_zone" {
  description = "Optional PostgreSQL availability zone for retrying a regional capacity failure."
  type        = string
  default     = null

  validation {
    condition     = var.postgresql_zone == null ? true : contains(["1", "2", "3"], var.postgresql_zone)
    error_message = "Use zone 1, 2, or 3, or let Azure select the zone."
  }
}

variable "postgresql_admin_password" {
  description = "PostgreSQL bootstrap administrator password supplied at plan and apply time."
  type        = string
  sensitive   = true
  ephemeral   = true
}

variable "postgresql_admin_password_version" {
  description = "Increment when rotating the PostgreSQL bootstrap administrator password."
  type        = number
  default     = 1
}
