using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Infrastructure.AutomaticSuggestions;
using SmartLost.MatchingService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.MatchingService.UnitTests.Runtime;

public sealed class AutomaticSuggestionWorkTests
{
    [Theory]
    [InlineData(true, 5)]
    [InlineData(false, 5)]
    [InlineData(true, null)]
    public async Task ProcessesAnExactWorkTokenAndCommitsEitherRankOrRemoval(bool textFirst, int? revision)
    {
        var id = Guid.NewGuid();
        var token = Guid.NewGuid();
        using var rows = new WorkRows(hasLock: true, id, token, revision);
        using var connection = new OfflineConnection();
        await using MatchingDbContext db = CreateContext(rows, connection);
        var work = new AutomaticSuggestionWork(db, new MatchingOptions { UseTextFirstSuggestions = textFirst });

        Assert.True(await work.ProcessNextAsync(CancellationToken.None));

        Assert.Equal(IsolationLevel.RepeatableRead, connection.Isolation);
        Assert.Equal(1, connection.Commits);
        Assert.Collection(rows.Writes, command =>
        {
            if (revision.HasValue)
            {
                Assert.Contains("INSERT INTO \"AutomaticSuggestionPairs\"", command.Sql, StringComparison.Ordinal);
                Assert.Contains("INSERT INTO \"AutomaticSuggestionVersions\"", command.Sql, StringComparison.Ordinal);
                Assert.Equal(textFirst, command.Sql.Contains("text_candidates", StringComparison.Ordinal));
                Assert.Contains(id, command.Arguments);
                Assert.Contains(revision.Value, command.Arguments);
            }
            else
            {
                Assert.StartsWith("DELETE FROM \"AutomaticSuggestionPairs\"", command.Sql, StringComparison.Ordinal);
                Assert.All(command.Arguments, argument => Assert.Equal(id, argument));
            }
        }, command =>
        {
            Assert.StartsWith("DELETE FROM \"AutomaticSuggestionWork\"", command.Sql, StringComparison.Ordinal);
            Assert.Equal([id, token], command.Arguments);
        });
    }

    [Theory]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 2)]
    public async Task LeavesTheQueueUnchangedWhenLockedOrEmpty(bool acquired, bool pending, int reads)
    {
        using var rows = new WorkRows(acquired, pending ? Guid.NewGuid() : null, Guid.NewGuid(), revision: 1);
        using var connection = new OfflineConnection();
        await using MatchingDbContext db = CreateContext(rows, connection);

        Assert.False(await new AutomaticSuggestionWork(db, new MatchingOptions()).ProcessNextAsync(CancellationToken.None));
        Assert.Equal(reads, rows.Reads);
        Assert.Empty(rows.Writes);
        Assert.Equal(0, connection.Commits);
    }

    [Fact]
    public async Task RankingFailureDefersOnlyTheClaimedTokenOutsideTheScoringTransaction()
    {
        var id = Guid.NewGuid();
        var token = Guid.NewGuid();
        using var rows = new WorkRows(hasLock: true, id, token, revision: 1, failRanking: true);
        using var connection = new OfflineConnection();
        await using MatchingDbContext db = CreateContext(rows, connection);

        await Assert.ThrowsAsync<IOException>(() => new AutomaticSuggestionWork(db, new MatchingOptions())
            .ProcessNextAsync(CancellationToken.None));
        Assert.Equal(0, connection.Commits);
        Assert.Collection(rows.Writes, command => Assert.True(command.InTransaction), command =>
        {
            Assert.StartsWith("UPDATE \"AutomaticSuggestionWork\"", command.Sql, StringComparison.Ordinal);
            Assert.False(command.InTransaction);
            Assert.Equal([id, token], command.Arguments);
        });
    }

    private static MatchingDbContext CreateContext(WorkRows rows, OfflineConnection connection)
    {
        return new MatchingDbContext(new DbContextOptionsBuilder<MatchingDbContext>()
            .UseNpgsql(connection)
            .AddInterceptors(rows).Options);
    }

    private sealed class OfflineConnection : DbConnection
    {
        private ConnectionState _state;

        [AllowNull]
        public override string ConnectionString { get; set; } = "Host=unused;Database=automatic_suggestion_tests";
        public override string Database => "automatic_suggestion_tests";
        public override string DataSource => "unused";
        public override string ServerVersion => "16.0";
        public override ConnectionState State => _state;
        public IsolationLevel Isolation
        {
            get; private set;
        }

        public int Commits
        {
            get; private set;
        }

        public override void Open()
        {
            _state = ConnectionState.Open;
        }

        public override void Close()
        {
            _state = ConnectionState.Closed;
        }

        public override void ChangeDatabase(string databaseName)
        {
            throw new NotSupportedException();
        }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            Isolation = isolationLevel;
            return new OfflineTransaction(this, Isolation, () => Commits++);
        }

        protected override DbCommand CreateDbCommand()
        {
            return new OfflineCommand();
        }
    }

    private sealed class OfflineTransaction(DbConnection connection, IsolationLevel isolation, Action commit) : DbTransaction
    {
        protected override DbConnection DbConnection => connection;
        public override IsolationLevel IsolationLevel => isolation;

        public override void Commit()
        {
            commit();
        }

        public override void Rollback()
        {
        }
    }

    private sealed class WorkRows(bool hasLock, Guid? id, Guid token, int? revision, bool failRanking = false)
        : DbCommandInterceptor, IDisposable
    {
        private readonly DataTable _lockRow = new();
        private readonly DataTable _workRow = new();
        public int Reads
        {
            get; private set;
        }

        public List<(string Sql, object?[] Arguments, bool InTransaction)> Writes { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            DataTable rows;
            if (Reads++ == 0)
            {
                rows = _lockRow;
                rows.Columns.Add("Value", typeof(bool));
                rows.Rows.Add(hasLock);
            }
            else
            {
                rows = _workRow;
                rows.Columns.Add("ListingId", typeof(Guid));
                rows.Columns.Add("SourceRevision", typeof(int));
                rows.Columns.Add("Token", typeof(Guid));
                if (id.HasValue)
                {
                    rows.Rows.Add(id.Value, (object?)revision ?? DBNull.Value, token);
                }
            }
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(rows.CreateDataReader()));
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Writes.Add((command.CommandText, [.. command.Parameters.Cast<DbParameter>().Select(parameter => parameter.Value)],
                command.Transaction is not null));
            if (failRanking && Writes.Count == 1)
            {
                throw new IOException("Simulated SQL execution failure");
            }
            return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(1));
        }

        public void Dispose()
        {
            _lockRow.Dispose();
            _workRow.Dispose();
        }
    }

    // Keep the provider's parameter types while substituting a transaction that never contacts the database.
    private sealed class OfflineCommand : DbCommand
    {
        private readonly NpgsqlCommand _inner = new();

        [AllowNull]
        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout
        {
            get; set;
        }

        public override CommandType CommandType
        {
            get; set;
        }

        public override bool DesignTimeVisible
        {
            get; set;
        }

        public override UpdateRowSource UpdatedRowSource
        {
            get; set;
        }

        protected override DbConnection? DbConnection
        {
            get; set;
        }

        protected override DbParameterCollection DbParameterCollection => _inner.Parameters;
        protected override DbTransaction? DbTransaction
        {
            get; set;
        }

        public override void Cancel()
        {
            throw new NotSupportedException();
        }

        public override int ExecuteNonQuery()
        {
            throw new NotSupportedException();
        }

        public override object? ExecuteScalar()
        {
            throw new NotSupportedException();
        }

        public override void Prepare()
        {
            throw new NotSupportedException();
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            throw new NotSupportedException();
        }

        protected override DbParameter CreateDbParameter()
        {
            return _inner.CreateParameter();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
