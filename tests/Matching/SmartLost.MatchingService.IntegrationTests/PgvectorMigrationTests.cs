using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Volumes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.Entities;
using SmartLost.MatchingService.Domain.ValueObjects;
using SmartLost.MatchingService.Infrastructure.Persistence;
using SmartLost.MatchingService.Infrastructure.Persistence.Repositories;
using Testcontainers.PostgreSql;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

/// <summary>pgvector enablement on fresh and upgraded Matching databases, using disposable containers only.</summary>
public sealed class PgvectorMigrationTests
{
    private const string PrecedingMigration = "20261122204036_AddDraftPhotoAnalyses";
    private const string DataDirectory = "/var/lib/postgresql/data";
    private const string PhotoModelIndex = "IX_ImageEmbeddings_PhotoId_ModelVersion_PreprocessingVersion";
    private const int Dinov3Dimensions = 1024;
    private const double Tolerance = 1e-6;

    private const string CosineRankingSql = """
        SELECT "Id", "Vector"::vector <=> @query::real[]::vector AS distance
        FROM "ImageEmbeddings"
        WHERE "ModelVersion" = @model AND "PreprocessingVersion" = @preprocessing AND cardinality("Vector") = @dimensions
        ORDER BY distance, "Id"
        """;

    [Fact]
    public async Task FreshDatabaseEnablesPgvectorAndRanksKnownVectorsByExactCosineDistance()
    {
        await using PostgreSqlContainer database = Database(MatchingPostgreSqlImages.Current).Build();
        await database.StartAsync();
        await using (MatchingDbContext context = Context(database))
        {
            await context.Database.MigrateAsync();
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        }

        await using NpgsqlConnection connection = await OpenAsync(database);
        Assert.Equal("0.8.7", await VectorExtensionVersionAsync(connection));
        Assert.Equal("_float4", await VectorColumnTypeAsync(connection));

        ImageEmbedding diagonal = Embedding(0.6f, 0.8f);
        ImageEmbedding nearest = Embedding(0.8f, 0.6f);
        ImageEmbedding orthogonal = Embedding(0f, 0f, 1f);
        ImageEmbedding opposite = Embedding(-0.6f, -0.8f);
        await using (MatchingDbContext context = Context(database))
        {
            context.ImageEmbeddings.AddRange(diagonal, nearest, orthogonal, opposite);
            await context.SaveChangesAsync();
        }

        // Cosine distance to [1, 0, ...] is 1 - x for these unit vectors.
        IReadOnlyList<(Guid Id, double Distance)> ranked = await RankAsync(connection, Vector(1f, 0f));
        Assert.Equal([nearest.Id, diagonal.Id, orthogonal.Id, opposite.Id], ranked.Select(item => item.Id));
        Assert.Equal(0.2, ranked[0].Distance, Tolerance);
        Assert.Equal(0.4, ranked[1].Distance, Tolerance);
        Assert.Equal(1.0, ranked[2].Distance, Tolerance);
        Assert.Equal(1.6, ranked[3].Distance, Tolerance);

        // Rolling back removes only the extension; the real[] vectors stay and the migration reapplies.
        await using (MatchingDbContext context = Context(database))
        {
            await context.GetService<IMigrator>().MigrateAsync(PrecedingMigration);
            Assert.Null(await VectorExtensionVersionAsync(connection));
            Assert.Equal(4L, await CountEmbeddingsAsync(connection));
            await context.Database.MigrateAsync();
        }

        Assert.Equal("0.8.7", await VectorExtensionVersionAsync(connection));
        Assert.Equal([nearest.Id, diagonal.Id, orthogonal.Id, opposite.Id], (await RankAsync(connection, Vector(1f, 0f))).Select(item => item.Id));
    }

    [Fact]
    public async Task ReusedPrecedingVolumeUpgradesAndKeepsItsDinov3EmbeddingRankable()
    {
        IVolume volume = new VolumeBuilder().WithName($"matching-pgvector-upgrade-{Guid.NewGuid():N}").Build();
        await volume.CreateAsync();
        try
        {
            var photo = new PhotoReference(Guid.NewGuid(), 3);
            var listingId = Guid.NewGuid();
            var embeddingId = Guid.NewGuid();
            float[] stored = Vector(0.6f, 0.8f);

            await using (PostgreSqlContainer preceding = Database(MatchingPostgreSqlImages.Preceding)
                .WithVolumeMount(volume, DataDirectory).Build())
            {
                await preceding.StartAsync();
                await using (MatchingDbContext context = Context(preceding))
                {
                    await context.GetService<IMigrator>().MigrateAsync(PrecedingMigration);
                }

                // Rows written by the preceding schema. The second model version sorts differently
                // under musl byte order and glibc en_US collation, so a stale index is observable.
                await using NpgsqlConnection connection = await OpenAsync(preceding);
                await InsertAsync(connection, embeddingId, listingId, photo, MatchingOptions.Dinov3Version, stored);
                await InsertAsync(connection, Guid.NewGuid(), listingId, photo,
                    new EmbeddingVersion("ONNX-COMMUNITY/legacy", MatchingOptions.Dinov3Version.PreprocessingVersion), Vector(1f, 0f));

                // Shut down cleanly, as an image switch would. The fixture disables fsync, so removal alone may lose rows.
                await connection.CloseAsync();
                await preceding.StopAsync();
            }

            await using PostgreSqlContainer current = Database(MatchingPostgreSqlImages.Current)
                .WithVolumeMount(volume, DataDirectory).Build();
            await current.StartAsync();
            await using (NpgsqlConnection stale = await OpenAsync(current))
            {
                Assert.Null(await VectorExtensionVersionAsync(stale));
                Assert.Equal(2L, await CountEmbeddingsAsync(stale));
                await ExecuteAsync(stale, "CREATE EXTENSION amcheck");

                // glibc collation disagrees with the musl-built index until the migration rebuilds it.
                PostgresException corrupted = await Assert.ThrowsAsync<PostgresException>(() => CheckIndexAsync(stale, PhotoModelIndex));
                Assert.Equal(PostgresErrorCodes.IndexCorrupted, corrupted.SqlState);
            }

            await using (MatchingDbContext context = Context(current))
            {
                Assert.Equal(["20261127115345_SearchCategoryBroadClass", "20261128115324_MapCoordinates", "20261128123746_EnablePgvector", "20261128142712_AddPublicationEmbeddingWork", "20261128150630_AddPhotoFocus", "20261128154158_TrackFocusCapacityResponses", "20261128215015_CanonicalPhotoCategories", "20261129102349_ListingTextRetrieval", "20261130100000_SparseTextRetrieval"],
                    await context.Database.GetPendingMigrationsAsync());
                await context.Database.MigrateAsync();
                Assert.Empty(await context.Database.GetPendingMigrationsAsync());

                ImageEmbedding existing = Assert.Single(await new ImageEmbeddingRepository(context)
                    .GetAsync([photo], MatchingOptions.Dinov3Version, CancellationToken.None));
                Assert.Equal(embeddingId, existing.Id);
                Assert.Equal(stored, existing.Vector);
            }

            await using NpgsqlConnection upgraded = await OpenAsync(current);
            Assert.Equal("0.8.7", await VectorExtensionVersionAsync(upgraded));
            Assert.Equal(2L, await CountEmbeddingsAsync(upgraded));
            Assert.Equal("_float4", await VectorColumnTypeAsync(upgraded));
            IReadOnlyList<string> indexes = await BtreeIndexesAsync(upgraded);
            Assert.Contains(PhotoModelIndex, indexes);
            foreach (string index in indexes)
            {
                await CheckIndexAsync(upgraded, index);
            }

            // cos([0.6, 0.8], [0.8, 0.6]) = 0.96; the other model version is not compatible.
            (Guid id, double distance) = Assert.Single(await RankAsync(upgraded, Vector(0.8f, 0.6f)));
            Assert.Equal(embeddingId, id);
            Assert.Equal(0.04, distance, Tolerance);
        }
        finally
        {
            await volume.DeleteAsync();
        }
    }

    [Fact]
    public void ComposeAndKubernetesPinTheTestedMatchingImage()
    {
        string root = RepositoryRoot();
        string[] files = ["docker-compose.yml", Path.Combine("deploy", "kubernetes", "base", "matching", "db-statefulset.yaml")];
        foreach (string file in files)
        {
            Assert.Contains($"image: {MatchingPostgreSqlImages.Current}", File.ReadAllText(Path.Combine(root, file)), StringComparison.Ordinal);
        }
    }

    private static PostgreSqlBuilder Database(string image)
    {
        return new PostgreSqlBuilder(image).WithDatabase("matching_pgvector_tests").WithUsername("matching_tests")
            .WithPassword("test-only-database-password");
    }

    private static MatchingDbContext Context(PostgreSqlContainer database)
    {
        return new MatchingDbContext(new DbContextOptionsBuilder<MatchingDbContext>().UseNpgsql(database.GetConnectionString()).Options);
    }

    private static async Task<NpgsqlConnection> OpenAsync(PostgreSqlContainer database)
    {
        var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        return connection;
    }

    private static float[] Vector(params float[] leading)
    {
        float[] vector = new float[Dinov3Dimensions];
        leading.CopyTo(vector, 0);
        return vector;
    }

    private static ImageEmbedding Embedding(params float[] leading)
    {
        return ImageEmbedding.Create(Guid.NewGuid(), new PhotoReference(Guid.NewGuid(), 1), MatchingOptions.Dinov3Version, Vector(leading));
    }

    private static async Task InsertAsync(
        NpgsqlConnection connection, Guid id, Guid listingId, PhotoReference photo, EmbeddingVersion version, float[] vector)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO "ImageEmbeddings" ("Id", "ListingId", "PhotoId", "PhotoRevision", "ModelVersion", "PreprocessingVersion", "Vector")
            VALUES (@id, @listing, @photo, @revision, @model, @preprocessing, @vector)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("listing", listingId);
        command.Parameters.AddWithValue("photo", photo.PhotoId);
        command.Parameters.AddWithValue("revision", photo.Revision);
        command.Parameters.AddWithValue("model", version.ModelVersion);
        command.Parameters.AddWithValue("preprocessing", version.PreprocessingVersion);
        command.Parameters.AddWithValue("vector", vector);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<IReadOnlyList<(Guid Id, double Distance)>> RankAsync(NpgsqlConnection connection, float[] query)
    {
        await using var command = new NpgsqlCommand(CosineRankingSql, connection);
        command.Parameters.AddWithValue("query", query);
        command.Parameters.AddWithValue("model", MatchingOptions.Dinov3Version.ModelVersion);
        command.Parameters.AddWithValue("preprocessing", MatchingOptions.Dinov3Version.PreprocessingVersion);
        command.Parameters.AddWithValue("dimensions", query.Length);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        List<(Guid Id, double Distance)> ranked = [];
        while (await reader.ReadAsync())
        {
            ranked.Add((reader.GetGuid(0), reader.GetDouble(1)));
        }

        return ranked;
    }

    private static async Task<string?> VectorExtensionVersionAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("SELECT extversion FROM pg_extension WHERE extname = 'vector'", connection);
        return (string?)await command.ExecuteScalarAsync();
    }

    private static async Task<long> CountEmbeddingsAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("SELECT COUNT(*) FROM \"ImageEmbeddings\"", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> VectorColumnTypeAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("""
            SELECT udt_name FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name = 'ImageEmbeddings' AND column_name = 'Vector'
            """, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<IReadOnlyList<string>> BtreeIndexesAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("""
            SELECT index_class.relname
            FROM pg_index
            JOIN pg_class index_class ON index_class.oid = pg_index.indexrelid
            JOIN pg_am ON pg_am.oid = index_class.relam
            WHERE index_class.relnamespace = 'public'::regnamespace AND pg_am.amname = 'btree'
            ORDER BY index_class.relname
            """, connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        var indexes = new List<string>();
        while (await reader.ReadAsync())
        {
            indexes.Add(reader.GetString(0));
        }

        return indexes;
    }

    private static async Task CheckIndexAsync(NpgsqlConnection connection, string index)
    {
        await using var command = new NpgsqlCommand("SELECT bt_index_check(quote_ident(@index)::regclass, true)", connection);
        command.Parameters.AddWithValue("index", index);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Aset.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Aset.slnx was not found above the test output directory.");
    }
}
