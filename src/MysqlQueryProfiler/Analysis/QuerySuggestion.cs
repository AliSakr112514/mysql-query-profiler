namespace MysqlQueryProfiler.Analysis;

public class QuerySuggestion
{
    public required string Category { get; init; }
    public required QueryScore Severity { get; init; }
    public required string Title { get; init; }
    public required string Recommendation { get; init; }
}
