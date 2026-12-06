using System.Data.Common;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace SmartLost.BuildingBlocks.Infrastructure.Diagnostics;

public sealed class DatabaseCommandMetrics : DbCommandInterceptor
{
    private static readonly Meter _meter = new("SmartLost.Database");
    private static readonly Histogram<double> _duration = _meter.CreateHistogram<double>("smartlost.database.command.duration", "s");

    public static DatabaseCommandMetrics Instance { get; } = new();

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        return Record(command, eventData, result);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
        DbDataReader result, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromResult(Record(command, eventData, result));
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        return Record(command, eventData, result);
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
        int result, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromResult(Record(command, eventData, result));
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        return Record(command, eventData, result);
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
        object? result, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromResult(Record(command, eventData, result));
    }

    private static TResult Record<TResult>(DbCommand command, CommandExecutedEventData data, TResult result)
    {
        if (_duration.Enabled)
        {
            _duration.Record(data.Duration.TotalSeconds, new KeyValuePair<string, object?>("operation", Operation(command, data.CommandSource)));
        }

        return result;
    }

    private static string Operation(DbCommand command, CommandSource source)
    {
        ReadOnlySpan<char> sql = command.CommandText.AsSpan().TrimStart();
        if (sql.StartsWith("/* smartlost:write */", StringComparison.Ordinal) ||
            source is CommandSource.SaveChanges or CommandSource.ExecuteUpdate or CommandSource.ExecuteDelete)
        {
            return "write";
        }

        if (source is CommandSource.LinqQuery || sql.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase))
        {
            return "read";
        }

        return sql.StartsWith("INSERT ", StringComparison.OrdinalIgnoreCase) ||
            sql.StartsWith("UPDATE ", StringComparison.OrdinalIgnoreCase) ||
            sql.StartsWith("DELETE ", StringComparison.OrdinalIgnoreCase) ? "write" : "other";
    }
}
