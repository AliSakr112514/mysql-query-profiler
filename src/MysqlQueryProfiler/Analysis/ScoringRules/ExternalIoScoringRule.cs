using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Analysis.ScoringRules;

public class ExternalIoScoringRule : IScoringRule
{
    public (QueryScore Score, List<QuerySuggestion> Suggestions) Evaluate(ProfiledQuery profiledQuery)
    {
        // This rule is a pass-through at query level — external I/O scoring
        // is applied at the report level via ProfilingReport.CapturedHttpCalls.
        // Individual queries don't have external I/O data.
        return (QueryScore.Green, new List<QuerySuggestion>());
    }
}
