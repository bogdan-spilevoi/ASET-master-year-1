using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Infrastructure.Persistence;
using SmartLost.MatchingService.Infrastructure.Persistence.Migrations;
using Xunit;

namespace SmartLost.MatchingService.UnitTests.Runtime;

public sealed class PublishedEmbeddingWorkTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ScheduleReturnsWhetherTheVectorIsAlreadyAvailableAndBindsThePublicationTime(bool alreadyEmbedded)
    {
        using var rows = new DataTable();
        rows.Columns.Add("Value", typeof(bool));
        rows.Rows.Add(alreadyEmbedded);
        var id = Guid.NewGuid();
        DateTime publishedAt = DateTime.UtcNow.AddSeconds(-1);
        var capture = new EmbeddingCommand(rows, id, publishedAt);
        DbContextOptions<MatchingDbContext> options = new DbContextOptionsBuilder<MatchingDbContext>()
            .UseNpgsql("Host=localhost;Database=publication-timing-test")
            .AddInterceptors(new NoConnection(), capture).Options;
        await using var db = new MatchingDbContext(options);

        Assert.Equal(alreadyEmbedded, await new PublishedEmbeddingWork(db)
            .ScheduleAsync(id, MatchingOptions.Dinov3Version, DateTime.UtcNow, publishedAt, CancellationToken.None));
        Assert.Equal(1, capture.Calls);
    }

    [Fact]
    public void MigrationAddsAnOptionalTimestampAndCanRemoveIt()
    {
        var migration = new PublicationSearchableTiming();
        AddColumnOperation added = Assert.IsType<AddColumnOperation>(Assert.Single(migration.UpOperations));
        Assert.Equal(("EmbeddingPreparationTasks", "PublicationStartedAtUtc", true), (added.Table, added.Name, added.IsNullable));
        DropColumnOperation removed = Assert.IsType<DropColumnOperation>(Assert.Single(migration.DownOperations));
        Assert.Equal((added.Table, added.Name), (removed.Table, removed.Name));
    }

    private sealed class NoConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(InterceptionResult.Suppress());
        }
    }

    private sealed class EmbeddingCommand(DataTable rows, Guid id, DateTime publishedAt) : DbCommandInterceptor
    {
        public int Calls
        {
            get; private set;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Calls++;
            Assert.Contains("INSERT INTO \"EmbeddingPreparationTasks\"", command.CommandText, StringComparison.Ordinal);
            Assert.Contains("ON CONFLICT", command.CommandText, StringComparison.Ordinal);
            Assert.Contains("SELECT COALESCE", command.CommandText, StringComparison.Ordinal);
            Assert.Contains(command.Parameters.Cast<DbParameter>(), parameter => Equals(parameter.Value, id));
            Assert.Contains(command.Parameters.Cast<DbParameter>(), parameter => Equals(parameter.Value, publishedAt));
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(rows.CreateDataReader()));
        }
    }
}
