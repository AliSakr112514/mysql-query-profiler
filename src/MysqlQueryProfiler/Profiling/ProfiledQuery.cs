using MysqlQueryProfiler.Analysis;
using MysqlQueryProfiler.Interception;

namespace MysqlQueryProfiler.Profiling;

public class ProfiledQuery
{
    public required CapturedQuery CapturedQuery { get; init; }
    public ExplainResult? ExplainResult { get; set; }
    public QueryMetrics Metrics { get; set; } = new();
    public QueryScore OverallScore { get; set; } = QueryScore.Green;
    public List<QuerySuggestion> Suggestions { get; set; } = new();
    public NplusOneGroup? NplusOneGroup { get; set; }
}
