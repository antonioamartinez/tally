resource "azurerm_container_app_environment" "tally" {
  name                       = "cae-${local.name}"
  location                   = azurerm_resource_group.tally.location
  resource_group_name        = azurerm_resource_group.tally.name
  logs_destination           = "log-analytics"
  log_analytics_workspace_id = azurerm_log_analytics_workspace.tally.id
  infrastructure_subnet_id   = azurerm_subnet.apps.id

  # Azure creates this resource group for the environment's own infrastructure. Naming it here
  # keeps later plans from wanting to replace the environment.
  infrastructure_resource_group_name = "ME_cae-${local.name}"

  workload_profile {
    name                  = "Consumption"
    workload_profile_type = "Consumption"
  }
}

# Signs the API's bearer tokens. The app requires at least 32 characters.
resource "random_password" "jwt_signing_key" {
  length  = 64
  special = false
}

resource "azurerm_container_app" "tally" {
  name                         = "ca-${local.name}"
  resource_group_name          = azurerm_resource_group.tally.name
  container_app_environment_id = azurerm_container_app_environment.tally.id
  revision_mode                = "Single"
  workload_profile_name        = "Consumption"

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.app.id]
  }

  registry {
    server   = azurerm_container_registry.tally.login_server
    identity = azurerm_user_assigned_identity.app.id
  }

  secret {
    name  = "database-connection-string"
    value = local.database_connection_string
  }

  secret {
    name  = "jwt-signing-key"
    value = random_password.jwt_signing_key.result
  }

  secret {
    name  = "appinsights-connection-string"
    value = azurerm_application_insights.tally.connection_string
  }

  # Container Apps ends TLS here and forwards plain HTTP to port 8080.
  ingress {
    external_enabled           = true
    target_port                = 8080
    transport                  = "auto"
    allow_insecure_connections = false

    traffic_weight {
      latest_revision = true
      percentage      = 100
    }
  }

  template {
    min_replicas = var.min_replicas
    max_replicas = var.max_replicas

    container {
      name   = "tally"
      image  = "${azurerm_container_registry.tally.login_server}/tally:${var.image_tag}"
      cpu    = 0.5
      memory = "1Gi"

      env {
        name  = "Database__Provider"
        value = "Postgres"
      }

      env {
        name        = "ConnectionStrings__Tally"
        secret_name = "database-connection-string"
      }

      # EF Core 9 and later take a lock while migrating, so replicas starting together don't race.
      env {
        name  = "Database__MigrateOnStartup"
        value = "true"
      }

      env {
        name  = "Database__SeedDemoData"
        value = tostring(var.seed_demo_data)
      }

      env {
        name  = "ApiDocs__Enabled"
        value = tostring(var.enable_api_docs)
      }

      env {
        name        = "Jwt__SigningKey"
        secret_name = "jwt-signing-key"
      }

      env {
        name  = "Telemetry__Exporter"
        value = "Otlp"
      }

      # The collector sidecar shares the replica's network, so it answers on localhost.
      env {
        name  = "OTEL_EXPORTER_OTLP_ENDPOINT"
        value = "http://localhost:4317"
      }

      # The ingress ends TLS and has no fixed address. Its source range inside the environment
      # isn't documented, so forwarded headers are trusted from any address. This assumes the
      # ingress is the only way in, adds the client's address last (the app reads only the last
      # entry) and sets X-Forwarded-Proto itself. None of these is verified yet. See "Known gaps"
      # in the README.
      env {
        name  = "ReverseProxy__KnownNetworks__0"
        value = "0.0.0.0/0"
      }

      env {
        name  = "ReverseProxy__KnownNetworks__1"
        value = "::/0"
      }

      # Migrations run before the app listens, so give the first start time.
      startup_probe {
        transport               = "HTTP"
        port                    = 8080
        path                    = "/health"
        interval_seconds        = 10
        timeout                 = 3
        failure_count_threshold = 10
      }

      # /health includes the database check: take a replica out of rotation when it can't reach
      # the database, but only restart it when the process stops answering at all.
      readiness_probe {
        transport = "HTTP"
        port      = 8080
        path      = "/health"
        timeout   = 3
      }

      liveness_probe {
        transport = "TCP"
        port      = 8080
      }
    }

    container {
      name   = "otel-collector"
      image  = "otel/opentelemetry-collector-contrib:0.166.0"
      cpu    = 0.25
      memory = "0.5Gi"
      args   = ["--config=env:OTELCOL_CONFIG"]

      env {
        name  = "OTELCOL_CONFIG"
        value = file("${path.module}/otel-collector.yaml")
      }

      env {
        name        = "APPLICATIONINSIGHTS_CONNECTION_STRING"
        secret_name = "appinsights-connection-string"
      }
    }
  }

  lifecycle {
    precondition {
      condition     = var.image_tag != null
      error_message = "Set image_tag to the tag you pushed to the registry. See infra/azure/README.md for the bootstrap order."
    }
  }

  # The identity has to be able to pull before the first revision starts.
  depends_on = [azurerm_role_assignment.app_acr_pull]
}
