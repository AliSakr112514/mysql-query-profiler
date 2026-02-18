using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Analysis.ScoringRules;

public interface IScoringRule
{
    (QueryScore Score, List<QuerySuggestion> Suggestions) Evaluate(
        ProfiledQuery profiledQuery);
}
