using System.Data.Common;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MysqlQueryProfiler.Interception;

public partial class ProfilingDbCommandInterceptor : DbCommandInterceptor
{
    private readonly IProfilingSessionAccessor _sessionAccessor;

    public ProfilingDbCommandInterceptor(IProfilingSessionAccessor sessionAccessor)
    {
        _sessionAccessor = sessionAccessor;
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        CaptureQuery(command, eventData.Duration);
        return await base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override DbDataReader ReaderExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result)
    {
        CaptureQuery(command, eventData.Duration);
        return base.ReaderExecuted(command, eventData, result);
    }

    public override async ValueTask<int> NonQueryExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        CaptureQuery(command, eventData.Duration);
        return await base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override int NonQueryExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        int result)
    {
        CaptureQuery(command, eventData.Duration);
        return base.NonQueryExecuted(command, eventData, result);
    }

    public override async ValueTask<object?> ScalarExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        object? result,
        CancellationToken cancellationToken = default)
    {
        CaptureQuery(command, eventData.Duration);
        return await base.ScalarExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override object? ScalarExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        object? result)
    {
        CaptureQuery(command, eventData.Duration);
        return base.ScalarExecuted(command, eventData, result);
    }

    private void CaptureQuery(DbCommand command, TimeSpan duration)
    {
        var session = _sessionAccessor.Current;
        if (session is null || !session.IsActive) return;

        var parameters = new Dictionary<string, object?>();
        foreach (DbParameter param in command.Parameters)
        {
            parameters[param.ParameterName] = param.Value;
        }

        var captured = new CapturedQuery
        {
            Sql = command.CommandText,
            Parameters = parameters,
            Duration = duration,
            StackTrace = new StackTrace(true).ToString(),
            NormalizedSql = NormalizeSql(command.CommandText)
        };

        session.AddQuery(captured);
    }

    private static string NormalizeSql(string sql)
    {
        // Replace parameter values with placeholders for grouping
        var normalized = ParameterPattern().Replace(sql, "?");
        normalized = NumberPattern().Replace(normalized, "?");
        normalized = StringPattern().Replace(normalized, "'?'");
        // Normalize whitespace
        normalized = WhitespacePattern().Replace(normalized.Trim(), " ");
        return normalized;
    }

    [GeneratedRegex(@"@p\w+")]
    private static partial Regex ParameterPattern();

    [GeneratedRegex(@"\b\d+\b")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"'[^']*'")]
    private static partial Regex StringPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();
}
