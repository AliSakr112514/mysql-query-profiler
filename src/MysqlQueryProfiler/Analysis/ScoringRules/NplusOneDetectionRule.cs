using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Analysis.ScoringRules;

public class NplusOneDetectionRule : IScoringRule
{
    public (QueryScore Score, List<QuerySuggestion> Suggestions) Evaluate(ProfiledQuery profiledQuery)
    {
        var suggestions = new List<QuerySuggestion>();

        if (profiledQuery.NplusOneGroup is null)
            return (QueryScore.Green, suggestions);

        var group = profiledQuery.NplusOneGroup;

        suggestions.Add(new QuerySuggestion
        {
            Category = "N+1 Detection",
            Severity = QueryScore.Red,
            Title = $"N+1 query pattern: {group.Occurrences} identical queries",
            Recommendation = $"This same query was executed {group.Occurrences} times with different parameter values. " +
                             "Why this is one of the worst performance patterns: " +
                             "instead of fetching all needed data in a single query, your code makes one query per item. " +
                             $"With {group.Occurrences} executions, you're making {group.Occurrences} round-trips to the database " +
                             "instead of 1. Each round-trip has network latency (~0.5-2ms), query parsing overhead, and execution cost. " +
                             $"Total overhead: ~{group.Occurrences * 1.5:F0}ms just in round-trip latency, before query execution. " +
                             "Fix (in order of preference): " +
                             "(1) Use .Include() / eager loading in EF Core to load related data in a single JOIN query; " +
                             "(2) Use .AsSplitQuery() if the JOIN produces too many columns; " +
                             "(3) Batch the IDs and use a single WHERE id IN (...) query; " +
                             "(4) If this is in a loop, refactor to load all data before the loop."
        });

        return (QueryScore.Red, suggestions);
    }
}
