locals {
  services = merge({
    auth-api        = { name = "auth", image = "auth-api", dll = "SmartLost.AuthService.Api", port = 8080, min_replicas = 0 }
    listings-api    = { name = "listings", image = "listings-api", dll = "SmartLost.ListingsService.Api", port = 8080, min_replicas = 0 }
    listings-photo  = { name = "photos", image = "listings-api", dll = "SmartLost.ListingsService.Api", port = 8082, min_replicas = 0 }
    matching-api    = { name = "matching", image = "matching-api", dll = "SmartLost.MatchingService.Api", port = 8080, min_replicas = 1 }
    auth-worker     = { name = "auth-outbox", image = "auth-worker", dll = "SmartLost.AuthService.Worker", port = 0, min_replicas = 1 }
    listings-worker = { name = "listings-outbox", image = "listings-worker", dll = "SmartLost.ListingsService.Worker", port = 0, min_replicas = 1 }
  }, { for name, worker in local.email_worker : name => worker.service })

  event_scaled_services = toset(concat(
    keys(local.outbox_scaling),
    local.matching_scaling_enabled ? ["matching-api"] : []
  ))
}

resource "azurerm_container_app" "service" {
  for_each = local.services

  name                         = "smartlost-stg-${each.value.name}"
  resource_group_name          = data.azurerm_resource_group.staging.name
  container_app_environment_id = data.azurerm_container_app_environment.staging.id
  workload_profile_name        = "Consumption"
  revision_mode                = "Single"
  tags                         = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.pull[each.key].id]
  }

  registry {
    server   = data.azurerm_container_registry.staging.login_server
    identity = azurerm_user_assigned_identity.pull[each.key].id
  }

  dynamic "secret" {
    for_each = toset(values(local.secret_environment[each.key]))
    content {
      name                = local.secret_aliases[secret.value]
      identity            = azurerm_user_assigned_identity.pull[each.key].id
      key_vault_secret_id = "${local.vault_uri}/secrets/${secret.value}"
    }
  }

  dynamic "secret" {
    for_each = try([local.outbox_scaling[each.key]], [])
    content {
      name                = "outbox-scale-db"
      identity            = azurerm_user_assigned_identity.pull[each.key].id
      key_vault_secret_id = "${local.vault_uri}/secrets/${secret.value.secret_name}"
    }
  }

  dynamic "secret" {
    for_each = each.key == "matching-api" ? local.matching_scaler_secrets : {}
    content {
      name                = secret.key
      identity            = azurerm_user_assigned_identity.pull[each.key].id
      key_vault_secret_id = "${local.vault_uri}/secrets/${secret.value}"
    }
  }

  dynamic "ingress" {
    for_each = each.value.port > 0 ? [each.value.port] : []
    content {
      external_enabled = false
      transport        = "http"
      target_port      = ingress.value

      traffic_weight {
        latest_revision = true
        percentage      = 100
      }
    }
  }

  template {
    min_replicas                = contains(local.event_scaled_services, each.key) ? 0 : each.value.min_replicas
    max_replicas                = 1
    polling_interval_in_seconds = contains(local.event_scaled_services, each.key) ? 15 : null
    cooldown_period_in_seconds  = contains(local.event_scaled_services, each.key) ? 90 : null

    dynamic "http_scale_rule" {
      for_each = each.key == "matching-api" && local.matching_scaling_enabled ? [1] : []
      content {
        name                = "matching-http"
        concurrent_requests = "1"
      }
    }

    dynamic "custom_scale_rule" {
      for_each = each.key == "matching-api" && local.matching_scaling_enabled ? local.matching_scale_rules : {}
      content {
        name             = custom_scale_rule.key
        custom_rule_type = custom_scale_rule.value.type
        metadata         = custom_scale_rule.value.metadata

        authentication {
          secret_name       = custom_scale_rule.value.secret
          trigger_parameter = custom_scale_rule.value.parameter
        }
      }
    }

    dynamic "custom_scale_rule" {
      for_each = try([local.outbox_scaling[each.key]], [])
      content {
        name             = "outbox-work"
        custom_rule_type = "postgresql"
        metadata = {
          query                      = trimspace(custom_scale_rule.value.query)
          targetQueryValue           = "1"
          activationTargetQueryValue = "0"
        }

        authentication {
          secret_name       = "outbox-scale-db"
          trigger_parameter = "connection"
        }
      }
    }

    container {
      name    = each.value.name
      image   = var.images[each.value.image]
      cpu     = 0.25
      memory  = "0.5Gi"
      command = ["/bin/sh", "-euc"]
      args = concat([<<-SH
        umask 077
        printf '%s' "$POSTGRESQL_CA_BUNDLE" > /tmp/smartlost-postgres-ca.pem
        exec dotnet "/app/${each.value.dll}.dll" "$@"
      SH
      ], ["smartlost"], try(local.service_arguments[each.key], []))

      dynamic "env" {
        for_each = local.service_environment[each.key]
        content {
          name  = env.key
          value = env.value
        }
      }

      dynamic "env" {
        for_each = local.secret_environment[each.key]
        content {
          name        = env.key
          secret_name = local.secret_aliases[env.value]
        }
      }

      dynamic "startup_probe" {
        for_each = each.value.port > 0 ? [each.value.port] : []
        content {
          transport               = "TCP"
          port                    = startup_probe.value
          interval_seconds        = 5
          failure_count_threshold = 24
        }
      }

      dynamic "readiness_probe" {
        for_each = each.key == "matching-api" ? [each.value.port] : []
        content {
          transport        = "HTTP"
          path             = "/health/ready"
          port             = readiness_probe.value
          interval_seconds = 10
          timeout          = 5
        }
      }
    }
  }

  depends_on = [azurerm_container_app.data, azurerm_role_assignment.registry, azurerm_role_assignment.secret]
}
