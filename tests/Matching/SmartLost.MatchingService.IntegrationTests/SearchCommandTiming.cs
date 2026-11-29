using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SmartLost.MatchingService.Infrastructure.Persistence;

namespace SmartLost.MatchingService.IntegrationTests;

internal sealed class SearchCommandTiming : DbCommandInterceptor
{
    public ConcurrentQueue<DatabaseCommandSample> Commands
    {
        get;
    } = new();

    public Action<DbCommand>? NextMatchingCommand
    {
        get; set;
    }

    public bool ExhaustiveLabels
    {
        get; set;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (ExhaustiveLabels && eventData.Context is MatchingDbContext)
        {
            command.CommandText = command.CommandText.Replace(
                "AND (bound.cutoff IS NULL OR d.\"CategoryDistance\" - @label_bonus <= bound.cutoff)", string.Empty, StringComparison.Ordinal);
        }
        return ValueTask.FromResult(result);
    }

    private T Record<T>(DbCommand command, CommandExecutedEventData data, string kind, T result)
    {
        Commands.Enqueue(new DatabaseCommandSample(data.Context is MatchingDbContext, data.Duration.TotalMilliseconds, kind, command.CommandText));
        if (data.Context is MatchingDbContext && NextMatchingCommand is Action<DbCommand> capture)
        {
            NextMatchingCommand = null;
            capture(command);
        }
        return result;
    }

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        return Record(command, eventData, "reader", result);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
        DbDataReader result, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromResult(ReaderExecuted(command, eventData, result));
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        return Record(command, eventData, "nonquery", result);
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        return ValueTask.FromResult(NonQueryExecuted(command, eventData, result));
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        return Record(command, eventData, "scalar", result);
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result,
        CancellationToken cancellationToken = default)
    {
        return ValueTask.FromResult(ScalarExecuted(command, eventData, result));
    }
}
