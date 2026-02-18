using MysqlQueryProfiler.Interception;

namespace MysqlQueryProfiler.Analysis;

public class NplusOneGroup
{
    public required string NormalizedSql { get; init; }
    public required int Occurrences { get; init; }
    public required List<CapturedQuery> Queries { get; init; }
    public string? CommonStackTracePrefix { get; init; }
}
