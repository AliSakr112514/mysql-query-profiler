namespace MysqlQueryProfiler.Interception;

public class CapturedQuery
{
    public string Sql { get; set; } = string.Empty;
    public Dictionary<string, object?> Parameters { get; set; } = new();
    public TimeSpan Duration { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string? StackTrace { get; set; }
    public long? RowsReturned { get; set; }

    /// <summary>
    /// Normalized SQL for grouping (parameters replaced with placeholders).
    /// </summary>
    public string NormalizedSql { get; set; } = string.Empty;
}
