locals {
  # Count outstanding claims as work so the scaler keeps a replica during delivery.
  outbox_scaling_predicate = <<-SQL
    "ProcessedOn" IS NULL AND "DeadLetteredAt" IS NULL
    AND ("NextAttemptAt" IS NULL OR "NextAttemptAt" <= CURRENT_TIMESTAMP
         OR "LeaseExpiresAt" > CURRENT_TIMESTAMP)
  SQL

  outbox_scaling = {
    for app, rule in {
      auth-worker = {
        secret_name = var.outbox_scaler_secrets.auth
        query       = <<-SQL
          SELECT CASE WHEN EXISTS (
            SELECT 1 FROM public."OutboxMessages"
            WHERE ${local.outbox_scaling_predicate}
              AND "Type" IN ('auth.user.created', 'auth.user.identity_changed')
          ) THEN 1 ELSE 0 END
        SQL
      }
      auth-email = {
        secret_name = var.outbox_scaler_secrets.auth
        query       = <<-SQL
          SELECT CASE WHEN EXISTS (
            SELECT 1 FROM public."OutboxMessages"
            WHERE ${local.outbox_scaling_predicate}
              AND "Type" = 'auth.email.confirmation_requested'
          ) THEN 1 ELSE 0 END
        SQL
      }
      listings-worker = {
        secret_name = var.outbox_scaler_secrets.listings
        query       = <<-SQL
          SELECT CASE WHEN EXISTS (
            SELECT 1 FROM public."OutboxMessages"
            WHERE ${local.outbox_scaling_predicate}
          ) OR EXISTS (
            SELECT "CategoryId" FROM public."CatalogSearchRefresh"
          ) THEN 1 ELSE 0 END
        SQL
      }
    } : app => rule if rule.secret_name != null && contains(keys(local.services), app)
  }
}
