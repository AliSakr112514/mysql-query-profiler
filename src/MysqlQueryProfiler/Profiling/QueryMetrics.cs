namespace MysqlQueryProfiler.Profiling;

public class QueryMetrics
{
    public TimeSpan ExecutionTime { get; set; }
    public long? RowsExamined { get; set; }
    public long? RowsReturned { get; set; }

    public double? RowsScanRatio =>
        RowsReturned is > 0 ? (double?)RowsExamined / RowsReturned : null;
}
