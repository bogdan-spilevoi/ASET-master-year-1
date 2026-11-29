namespace SmartLost.MatchingService.IntegrationTests;

/// <summary>Database images for the Matching PostgreSQL fixtures.</summary>
internal static class MatchingPostgreSqlImages
{
    /// <summary>PostgreSQL 16.16 with pgvector 0.8.7, pinned identically in Compose and Kubernetes.</summary>
    public const string Current =
        "pgvector/pgvector:0.8.7-pg16-trixie@sha256:c28c0b700f3f1b5eec14082b31ad6e7c8a566d14386323609c615315e7c0ffc8";

    /// <summary>The image Matching used before pgvector; only the volume upgrade test starts it.</summary>
    public const string Preceding = "postgres:16-alpine";
}
