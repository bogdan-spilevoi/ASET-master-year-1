locals {
  email_confirmation = {
    EmailConfirmation__ConfirmationBaseUrl = "${local.website_url}/api/auth/confirm-email"
    EmailConfirmation__TokenExpiryHours    = "24"
  }

  email_worker = var.smtp == null ? {} : {
    auth-email = {
      service = { name = "auth-email", image = "auth-worker", dll = "SmartLost.AuthService.Worker", port = 0, min_replicas = 1 }
      environment = merge(local.dotnet_environment, local.email_confirmation, {
        Worker__Mode                 = "Email"
        OutboxDelivery__PollInterval = "00:00:02"
        Smtp__Host                   = var.smtp.host
        Smtp__Port                   = tostring(var.smtp.port)
        Smtp__FromAddress            = var.smtp.from_address
        Smtp__EnableSsl              = "true"
      })
      secrets = {
        ConnectionStrings__AuthDatabase  = "staging-auth-db-runtime"
        EmailConfirmation__EncryptionKey = "staging-email-confirmation-key"
        Smtp__UserName                   = "staging-smtp-username"
        Smtp__Password                   = "staging-smtp-password"
      }
    }
  }
}
