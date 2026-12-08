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
