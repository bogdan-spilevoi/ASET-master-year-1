locals {
  broker = {
    RabbitMq__HostName    = "smartlost-stg-rabbitmq"
    RabbitMq__Port        = "5672"
    RabbitMq__VirtualHost = "smartlost"
    RabbitMq__Exchange    = "smartlost.events"
    RabbitMq__UserName    = "smartlost"
  }
  matching_queues = {
    draft-analysis    = "smartlost.matching.draft-analysis"
    listing-snapshots = "smartlost.matching.listing-snapshots"
  }
  # The bootstrap shell can discard environment variable names containing dots.
  matching_bindings = [
    "--RabbitMq:Bindings:${local.matching_queues.draft-analysis}:0=listings.draft.analysis-requested",
    "--RabbitMq:Bindings:${local.matching_queues.listing-snapshots}:0=listings.listing.search-snapshot",
  ]
  service_arguments = {
    auth-worker = [
      "--RabbitMq:Bindings:smartlost.auth.identity:0=auth.user.created",
      "--RabbitMq:Bindings:smartlost.auth.identity:1=auth.user.identity_changed",
    ]
    listings-worker = concat(local.matching_bindings, [
      "--RabbitMq:Bindings:smartlost.listings.notifications:0=listings.*",
    ])
    matching-api = local.matching_bindings
  }
  jwt = {
    Jwt__Issuer                 = "AuthService"
    Jwt__Audience               = "AuthService"
    Jwt__ExpiryMinutes          = "60"
    Jwt__RefreshTokenExpiryDays = "7"
  }
  dotnet_environment = {
    DOTNET_ENVIRONMENT           = "Production"
    POSTGRESQL_CA_BUNDLE         = file(var.postgresql_ca_bundle_path)
    Logging__LogLevel__Default   = "Information"
    Logging__LogLevel__Microsoft = "Warning"
  }
  service_environment = merge({
    auth-api = merge(local.dotnet_environment, local.jwt, local.email_confirmation, {
      ASPNETCORE_URLS = "http://+:8080"
    })
    auth-worker = merge(local.dotnet_environment, local.broker, {
      Worker__Mode                 = "Publish"
      OutboxDelivery__PollInterval = "00:00:02"
      RabbitMq__ConnectionName     = "smartlost-auth-identity"
    })
    listings-api = merge(local.dotnet_environment, local.jwt, {
      ASPNETCORE_URLS           = "http://+:8080"
      DraftAnalysis__Enabled    = "true"
      MatchingAnalysis__BaseUrl = local.private_urls["matching-api"]
    })
    listings-photo = merge(local.dotnet_environment, {
      ASPNETCORE_URLS = "http://+:8082"
    })
    listings-worker = merge(local.dotnet_environment, local.broker, {
      Worker__Mode                 = "Publish"
      OutboxDelivery__PollInterval = "00:00:02"
      RabbitMq__ConnectionName     = "smartlost-listings-outbox"
    })
    matching-api = merge(local.dotnet_environment, local.broker, {
      ASPNETCORE_URLS                   = "http://+:8080"
      ListingsPhotos__BaseUrl           = local.private_urls["listings-photo"]
      DraftAnalysis__WorkerEnabled      = "true"
      ListingSnapshots__ConsumerEnabled = "true"
      Matching__VisualLabelMaximumBonus = "0.02"
      Matching__UseTextFirstSuggestions = "true"
      Matching__TextSimilarityWeight    = "0.35"
      AiRuntime__CallTimeout            = "00:02:00"
      RabbitMq__ConnectionName          = "matching-draft-analysis"
    })
  }, { for name, worker in local.email_worker : name => worker.environment })
  secret_environment = merge({
    auth-api = {
      ConnectionStrings__AuthDatabase  = "staging-auth-db-runtime"
      ConnectionStrings__Redis         = "staging-redis-connection"
      EmailConfirmation__EncryptionKey = "staging-email-confirmation-key"
      Jwt__SigningKey                  = "staging-jwt-signing-key"
    }
    auth-worker = {
      ConnectionStrings__AuthDatabase = "staging-auth-db-runtime"
      RabbitMq__Password              = "staging-rabbitmq-password"
    }
    listings-api = {
      ConnectionStrings__ListingsDatabase = "staging-listings-db-runtime"
      ConnectionStrings__Redis            = "staging-redis-connection"
      Jwt__SigningKey                     = "staging-jwt-signing-key"
      ListingsPhotos__ApiKey              = "staging-listings-photos-key"
    }
    listings-photo = {
      ConnectionStrings__ListingsDatabase = "staging-listings-db-runtime"
      ListingsPhotos__ApiKey              = "staging-listings-photos-key"
    }
    listings-worker = {
      ConnectionStrings__ListingsDatabase = "staging-listings-db-runtime"
      RabbitMq__Password                  = "staging-rabbitmq-password"
    }
    matching-api = {
      ConnectionStrings__MatchingDatabase = "staging-matching-db-runtime"
      ConnectionStrings__Redis            = "staging-redis-connection"
      ListingsPhotos__ApiKey              = "staging-listings-photos-key"
      AiRuntime__BaseUrl                  = "staging-ai-runtime-base-url"
      AiRuntime__ApiKey                   = "staging-ai-runtime-api-key"
      RabbitMq__Password                  = "staging-rabbitmq-password"
    }
    rabbitmq = { RABBITMQ_DEFAULT_PASS = "staging-rabbitmq-password" }
    redis    = { REDIS_PASSWORD = "staging-redis-password" }
    frontend = {}
  }, { for name, worker in local.email_worker : name => worker.secrets })

  secret_aliases = {
    for name in toset(flatten([for settings in values(local.secret_environment) : values(settings)])) :
    name => (name == "staging-email-confirmation-key" ? "email-key" : trimprefix(name, "staging-"))
  }
}
