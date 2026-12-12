using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartLost.MatchingService.Infrastructure.Persistence.Migrations;

/// <summary>
/// Enables pgvector for exact cosine ranking. <c>ImageEmbeddings.Vector</c> stays <c>real[]</c>;
/// queries cast it with <c>"Vector"::vector</c>, so stored embeddings need no rewrite or re-inference.
/// </summary>
public partial class EnablePgvector : Migration
{
    /// <summary>Matching tables whose text indexes may have been built by the former Alpine (musl) image.</summary>
    private static readonly string[] _reindexedTables =
        ["__EFMigrationsHistory", "EmbeddingPreparationTasks", "ImageEmbeddings", "PhotoAnalyses", "SearchListings"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Managed PostgreSQL may check extension-install privileges even with IF NOT EXISTS.
        migrationBuilder.Sql("""
            DO $pgvector$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'vector') THEN
                    CREATE EXTENSION IF NOT EXISTS vector;
                END IF;
            END;
            $pgvector$;
            """);

        // The pgvector image uses glibc collation; musl-built text B-tree indexes are misordered there.
        // Rebuilding keeps unique targets and lookups correct on a reused volume; fresh databases are empty.
        foreach (string table in _reindexedTables)
        {
            migrationBuilder.Sql($"REINDEX TABLE \"{table}\";");
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterDatabase()
            .OldAnnotation("Npgsql:PostgresExtension:vector", ",,");

        // Npgsql does not drop removed extensions; without CASCADE this fails if a later object still needs vector.
        migrationBuilder.Sql("DROP EXTENSION IF EXISTS vector;");
    }
}
