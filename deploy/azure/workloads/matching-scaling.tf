locals {
  matching_scaling_enabled = var.matching_scaler_secrets != null
  matching_scaler_secrets = local.matching_scaling_enabled ? {
    matching-scale-broker = var.matching_scaler_secrets.rabbitmq
    matching-scale-db     = var.matching_scaler_secrets.postgresql
  } : {}

  # Match the hosted workers' eligibility rules. Keep Processing rows active until
  # completion or lease recovery, even when their next claim is in the future.
  matching_pending_work = <<-SQL
    SELECT CASE WHEN EXISTS (
      SELECT 1 FROM public."PhotoAnalyses"
      WHERE "State" = 'Processing'
         OR ("State" = 'Pending' AND "AvailableAt" <= CURRENT_TIMESTAMP)
    ) OR EXISTS (
      SELECT 1 FROM public."PhotoFocusJobs"
      WHERE "State" = 'Processing'
         OR ("State" = 'Pending' AND "DueAt" <= CURRENT_TIMESTAMP)
    ) OR EXISTS (
      SELECT 1 FROM public."EmbeddingPreparationTasks"
      WHERE "IsPublicationWork" AND (
        ("State" = 'Processing' AND "LeaseExpiresAtUtc" IS NOT NULL)
        OR ("State" = 'Pending' AND ("NextAttemptAtUtc" IS NULL OR "NextAttemptAtUtc" <= CURRENT_TIMESTAMP))
      )
    ) OR EXISTS (
      SELECT 1 FROM public."AutomaticSuggestionWork"
      WHERE "AvailableAt" <= CURRENT_TIMESTAMP
    ) OR EXISTS (
      SELECT 1 FROM public."SearchListings"
      WHERE NOT "LexicallyIndexed" AND "Eligible" AND "ChangeSequence" > 0 AND "CurrentPhotoId" IS NOT NULL
    ) THEN 1 ELSE 0 END
  SQL

  matching_scale_rules = merge(
    {
      for name, queue in local.matching_queues : name => {
        type      = "rabbitmq"
        secret    = "matching-scale-broker"
        parameter = "host"
        metadata = {
          queueName       = queue
          protocol        = "amqp"
          mode            = "QueueLength"
          value           = "1"
          activationValue = "0"
        }
      }
    },
    {
      pending-postgresql-work = {
        type      = "postgresql"
        secret    = "matching-scale-db"
        parameter = "connection"
        metadata = {
          query                      = trimspace(local.matching_pending_work)
          targetQueryValue           = "1"
          activationTargetQueryValue = "0"
        }
      }
    }
  )
}
