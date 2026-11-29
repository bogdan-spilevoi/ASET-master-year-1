using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Domain.ValueObjects;

namespace SmartLost.MatchingService.Infrastructure.Persistence;

public sealed class PostgresEmbeddingTargetLock(MatchingDbContext context) : IEmbeddingTargetLock
{
    public async Task<IAsyncDisposable?> TryAcquireAsync(Guid listingId, PhotoReference photo, EmbeddingVersion version,
        CancellationToken cancellationToken)
    {
        long key = BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new
            {
                listingId,
                photo,
                version
            })));
        // A dedicated session holds the lock through inference and the result commit.
        // Closing this non-pooled connection releases the lock even after cancellation.
        var settings = new NpgsqlConnectionStringBuilder(context.Database.GetConnectionString())
        {
            Pooling = false
        };
        var connection = new NpgsqlConnection(settings.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock($1)", connection);
            command.Parameters.Add(new NpgsqlParameter<long>
            {
                TypedValue = key
            });
            if (await command.ExecuteScalarAsync(cancellationToken) is true)
            {
                return connection;
            }
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }
}
