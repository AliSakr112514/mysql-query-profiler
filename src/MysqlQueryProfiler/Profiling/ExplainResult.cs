namespace MysqlQueryProfiler.Profiling;

public class ExplainResult
{
    public string? AccessType { get; set; }
    public string? Table { get; set; }
    public long? RowsExamined { get; set; }
    public long? RowsProduced { get; set; }
    public double? Filtered { get; set; }
    public string? PossibleKeys { get; set; }
    public string? KeyUsed { get; set; }
    public long? KeyLength { get; set; }
    public bool UsesFilesort { get; set; }
    public bool UsesTemporaryTable { get; set; }
    public bool IsFullTableScan { get; set; }
    public string? Extra { get; set; }
    public double? QueryCost { get; set; }
    public double? ReadCost { get; set; }
    public double? EvalCost { get; set; }
    public string? DataRead { get; set; }
    public string RawJson { get; set; } = string.Empty;

    // EXPLAIN ANALYZE fields
    public long? ActualRows { get; set; }
    public double? ActualTimeFirstRow { get; set; }
    public double? ActualTimeLastRow { get; set; }

    /// <summary>
    /// Nested tables in the EXPLAIN (for JOINs).
    /// </summary>
    public List<ExplainResult> NestedTables { get; set; } = new();
}
