variable "subscription_id" {
  description = "Subscription that already hosts the SmartLost staging platform."
  type        = string
}

variable "environment_name" {
  type = string
}

variable "registry_name" {
  type = string
}

variable "vault_name" {
  type = string
}

variable "broker_storage_account_name" {
  description = "Globally unique storage account for the RabbitMQ file share."
  type        = string
}

variable "rabbitmq_small_profile" {
  description = "Use 0.25 vCPU and 0.5 GiB for RabbitMQ on healthy low-traffic staging."
  type        = bool
  default     = false
  nullable    = false
}

variable "postgresql_ca_bundle_path" {
  description = "Path to a PEM bundle of the published Azure PostgreSQL root CAs."
  type        = string
}

variable "smtp" {
  description = "Staging sender and SMTP relay settings. The relay must support authenticated submission with STARTTLS."
  type = object({
    host         = string
    port         = optional(number, 587)
    from_address = string
  })
  default = null

  validation {
    condition = var.smtp == null ? true : (
      can(regex("^[A-Za-z0-9][A-Za-z0-9.-]*$", var.smtp.host)) &&
      var.smtp.port >= 1 && var.smtp.port <= 65535 && floor(var.smtp.port) == var.smtp.port && var.smtp.port != 465 &&
      can(regex("^[^@[:space:]]+@[^@[:space:]]+$", var.smtp.from_address))
    )
    error_message = "Use an SMTP hostname, a STARTTLS submission port such as 587, and the sender's email address."
  }
}

variable "outbox_scaler_secrets" {
  description = "Key Vault secret names for the optional Auth and Listings PostgreSQL scale rules."
  type = object({
    auth     = optional(string)
    listings = optional(string)
  })
  default  = {}
  nullable = false

  validation {
    condition = alltrue([
      for secret_name in values(var.outbox_scaler_secrets) :
      secret_name == null ? true : can(regex("^[A-Za-z0-9-]{1,127}$", secret_name))
    ])
    error_message = "Use valid Key Vault secret names for the outbox scaler connections."
  }
}

variable "matching_scaler_secrets" {
  description = "Key Vault secret names for Matching scale-to-zero. Both connection URIs are required to enable it."
  type = object({
    rabbitmq   = string
    postgresql = string
  })
  default = null

  validation {
    condition = var.matching_scaler_secrets == null ? true : (
      alltrue([
        for name in values(var.matching_scaler_secrets) :
        can(regex("^[A-Za-z0-9-]{1,127}$", name))
      ]) && try(lower(var.matching_scaler_secrets.rabbitmq) != lower(var.matching_scaler_secrets.postgresql), false)
    )
    error_message = "Use two distinct, valid Key Vault secret names for the Matching scalers."
  }
}

variable "images" {
  description = "Scanned runtime image references from the staging ACR, pinned by SHA-256 digest."
  type        = map(string)

  validation {
    condition = alltrue([
      for image in values(var.images) :
      startswith(image, "${var.registry_name}.azurecr.io/") && can(regex("@sha256:[0-9a-f]{64}$", image))
    ])
    error_message = "Use SHA-256 image references from the configured ACR."
  }
}
