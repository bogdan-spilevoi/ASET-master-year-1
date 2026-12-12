locals {
  frontend_nginx = replace(
    replace(
      replace(
        replace(
          file("${path.module}/../../../frontend/nginx.conf"),
          "http://auth-service:80", local.private_urls["auth-api"],
        ),
        "http://listings-service:80", local.private_urls["listings-api"],
      ),
      "proxy_set_header Host $http_host;",
      join("\n        ", [
        "proxy_set_header Host $proxy_host;",
        "proxy_set_header Origin $smartlost_origin;",
        "proxy_ssl_server_name on;",
        "proxy_ssl_verify on;",
        "proxy_ssl_verify_depth 3;",
        "proxy_ssl_trusted_certificate /etc/ssl/certs/ca-certificates.crt;",
      ]),
    ),
    "http {",
    <<-NGINX
    http {
        map_hash_bucket_size 128;
        # ACA routes on the upstream Host. Translate only the configured website Origin.
        map $http_origin $smartlost_origin {
            "" "";
            "${local.website_url}" https://$proxy_host;
            default "null";
        }
    NGINX
  )
}

resource "azurerm_container_app" "frontend" {
  name                         = "smartlost-stg-web"
  resource_group_name          = data.azurerm_resource_group.staging.name
  container_app_environment_id = data.azurerm_container_app_environment.staging.id
  workload_profile_name        = "Consumption"
  revision_mode                = "Single"
  tags                         = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.pull["frontend"].id]
  }

  registry {
    server   = data.azurerm_container_registry.staging.login_server
    identity = azurerm_user_assigned_identity.pull["frontend"].id
  }

  ingress {
    external_enabled = true
    transport        = "http"
    target_port      = 8080

    traffic_weight {
      latest_revision = true
      percentage      = 100
    }
  }

  template {
    min_replicas = 0
    max_replicas = 1

    container {
      name    = "web"
      image   = var.images.frontend
      cpu     = 0.25
      memory  = "0.5Gi"
      command = ["/bin/sh", "-euc"]
      args = [<<-SH
        umask 077
        printf '%s' "$FRONTEND_NGINX" > /tmp/smartlost-nginx.conf
        exec nginx -c /tmp/smartlost-nginx.conf -g 'daemon off;'
      SH
      ]

      env {
        name  = "FRONTEND_NGINX"
        value = local.frontend_nginx
      }

      readiness_probe {
        transport        = "HTTP"
        path             = "/healthz"
        port             = 8080
        interval_seconds = 10
      }
    }
  }

  depends_on = [azurerm_container_app.service, azurerm_role_assignment.registry]
}
