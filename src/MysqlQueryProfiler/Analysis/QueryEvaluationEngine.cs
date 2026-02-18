using MysqlQueryProfiler.Analysis.ScoringRules;
using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Analysis;

public class QueryEvaluationEngine : IQueryEvaluationEngine
{
    private readonly IEnumerable<IScoringRule> _rules;

    public QueryEvaluationEngine(IEnumerable<IScoringRule> rules)
    {
        _rules = rules;
    }

    public void Evaluate(ProfiledQuery profiledQuery)
    {
        var worstScore = QueryScore.Green;
        var allSuggestions = new List<QuerySuggestion>();

        foreach (var rule in _rules)
        {
            var (score, suggestions) = rule.Evaluate(profiledQuery);
            allSuggestions.AddRange(suggestions);
            if (score > worstScore) worstScore = score;
        }

        profiledQuery.OverallScore = worstScore;
        profiledQuery.Suggestions = allSuggestions;
    }
}
