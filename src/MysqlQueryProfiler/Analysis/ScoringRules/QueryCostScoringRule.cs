using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Analysis.ScoringRules;

public class QueryCostScoringRule : IScoringRule
{
    public (QueryScore Score, List<QuerySuggestion> Suggestions) Evaluate(ProfiledQuery profiledQuery)
    {
        var suggestions = new List<QuerySuggestion>();
        var explain = profiledQuery.ExplainResult;
        var cost = explain?.QueryCost;

        if (cost is null)
            return (QueryScore.Green, suggestions);

        // Build cost breakdown info
        var costBreakdown = "";
        if (explain!.ReadCost.HasValue || explain.EvalCost.HasValue)
        {
            var parts = new List<string>();
            if (explain.ReadCost.HasValue) parts.Add($"read_cost={explain.ReadCost:F1}");
            if (explain.EvalCost.HasValue) parts.Add($"eval_cost={explain.EvalCost:F1}");
            costBreakdown = $" Breakdown: {string.Join(", ", parts)}. " +
                            "Read cost = I/O to fetch rows from storage. Eval cost = CPU to evaluate conditions on fetched rows. ";
        }

        if (cost <= 100)
        {
            suggestions.Add(new QuerySuggestion
            {
                Category = "Query Cost",
                Severity = QueryScore.Green,
                Title = $"Low query cost: {cost:F1}",
                Recommendation = $"MySQL optimizer estimates a total cost of {cost:F1} for this query, which is excellent. " +
                                 "The cost represents MySQL's internal estimate of the I/O and CPU work needed. " +
                                 "Low cost means MySQL can execute this query with minimal resources." + costBreakdown
            });
            return (QueryScore.Green, suggestions);
        }

        if (cost <= 1000)
        {
            suggestions.Add(new QuerySuggestion
            {
                Category = "Query Cost",
                Severity = QueryScore.Yellow,
                Title = $"Moderate query cost: {cost:F1}",
                Recommendation = $"MySQL optimizer estimates a cost of {cost:F1} (optimal: <100). " +
                                 "Why this matters: cost is MySQL's estimate of total work (I/O + CPU). " +
                                 "A cost of {cost:F1} means MySQL expects to read a significant amount of data. " +
                                 costBreakdown +
                                 "As data grows, this cost will increase. " +
                                 "Fix: adding indexes reduces read_cost (fewer disk pages to fetch); " +
                                 "narrowing WHERE conditions reduces eval_cost (fewer rows to evaluate)."
            });
            return (QueryScore.Yellow, suggestions);
        }

        suggestions.Add(new QuerySuggestion
        {
            Category = "Query Cost",
            Severity = QueryScore.Red,
            Title = $"High query cost: {cost:F1}",
            Recommendation = $"MySQL optimizer estimates a cost of {cost:F1} (threshold: 1000). " +
                             "This is an expensive query. " + costBreakdown +
                             "High cost means MySQL expects to do substantial I/O (reading many pages from disk/buffer) " +
                             "and CPU work (evaluating many rows). " +
                             "Common causes: (1) full table scan on a large table; " +
                             "(2) joining multiple large tables without proper indexes; " +
                             "(3) sorting large result sets without an index (filesort). " +
                             "Fix: the EXPLAIN details above will show which tables contribute most to the cost — " +
                             "focus on adding indexes for the highest-cost table accesses first."
        });
        return (QueryScore.Red, suggestions);
    }
}
