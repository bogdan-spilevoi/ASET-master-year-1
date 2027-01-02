resource "azurerm_storage_account" "broker" {
  name                            = var.broker_storage_account_name
  resource_group_name             = data.azurerm_resource_group.staging.name
  location                        = data.azurerm_resource_group.staging.location
  account_kind                    = "StorageV2"
  account_tier                    = "Standard"
  account_replication_type        = "LRS"
  min_tls_version                 = "TLS1_2"
  allow_nested_items_to_be_public = false
  tags                            = local.tags

  network_rules {
    default_action             = "Deny"
    bypass                     = ["AzureServices"]
    virtual_network_subnet_ids = [data.azurerm_container_app_environment.staging.infrastructure_subnet_id]
  }
}

resource "azurerm_storage_share" "broker" {
  name               = "rabbitmq"
  storage_account_id = azurerm_storage_account.broker.id
  quota              = 5
}

resource "azurerm_container_app_environment_storage" "broker" {
  name                         = "rabbitmq"
  container_app_environment_id = data.azurerm_container_app_environment.staging.id
  account_name                 = azurerm_storage_account.broker.name
  share_name                   = azurerm_storage_share.broker.name
  access_key                   = azurerm_storage_account.broker.primary_access_key
  access_mode                  = "ReadWrite"
}

resource "azurerm_container_app" "data" {
  for_each = { rabbitmq = 5672, redis = 6379 }

  name                         = "smartlost-stg-${each.key}"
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

  ingress {
    external_enabled = false
    transport        = "tcp"
    target_port      = each.value
    exposed_port     = each.value

    traffic_weight {
      latest_revision = true
      percentage      = 100
    }
  }

  template {
    min_replicas = 1
    max_replicas = 1

    dynamic "volume" {
      for_each = each.key == "rabbitmq" ? [azurerm_container_app_environment_storage.broker.name] : []
      content {
        name          = "broker-data"
        storage_type  = "AzureFile"
        storage_name  = volume.value
        mount_options = "uid=999,gid=999,dir_mode=0700,file_mode=0600"
      }
    }

    container {
      name    = each.key
      image   = var.images[each.key]
      cpu     = each.key == "rabbitmq" && !var.rabbitmq_small_profile ? 0.5 : 0.25
      memory  = each.key == "rabbitmq" && !var.rabbitmq_small_profile ? "1Gi" : "0.5Gi"
      command = each.key == "redis" ? ["/bin/sh", "-euc"] : null
      args = each.key == "redis" ? [<<-SH
        umask 077
        config=/tmp/smartlost-redis.conf
        printf 'requirepass %s\nsave ""\nappendonly no\nmaxmemory 64mb\nmaxmemory-policy allkeys-lru\n' "$REDIS_PASSWORD" > "$config"
        if [ "$(id -u)" -eq 0 ]; then chown redis:redis "$config"; fi
        exec /usr/local/bin/docker-entrypoint.sh redis-server "$config"
      SH
      ] : null

      dynamic "env" {
        for_each = each.key == "rabbitmq" ? {
          RABBITMQ_DEFAULT_USER               = "smartlost"
          RABBITMQ_DEFAULT_VHOST              = "smartlost"
          RABBITMQ_NODENAME                   = "rabbit@localhost"
          RABBITMQ_SERVER_ADDITIONAL_ERL_ARGS = "+S 2:2 +A 4"
          RABBITMQ_CTL_ERL_ARGS               = "+S 1:1 +A 2"
        } : {}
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

      dynamic "volume_mounts" {
        for_each = each.key == "rabbitmq" ? ["broker-data"] : []
        content {
          name = volume_mounts.value
          path = "/var/lib/rabbitmq"
        }
      }

      startup_probe {
        transport               = "TCP"
        port                    = each.value
        interval_seconds        = 5
        failure_count_threshold = 30
      }

      readiness_probe {
        transport        = "TCP"
        port             = each.value
        interval_seconds = 10
      }
    }
  }

  depends_on = [azurerm_role_assignment.registry, azurerm_role_assignment.secret]
}
