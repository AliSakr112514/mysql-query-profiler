using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.Profiling;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Analysis.ScoringRules;

public class ExecutionTimeScoringRule : IScoringRule
{
    private readonly QueryProfilerOptions _options;

    public ExecutionTimeScoringRule(IOptions<QueryProfilerOptions> options)
    {
        _options = options.Value;
    }

    public (QueryScore Score, List<QuerySuggestion> Suggestions) Evaluate(ProfiledQuery profiledQuery)
    {
        var ms = profiledQuery.Metrics.ExecutionTime.TotalMilliseconds;
        var suggestions = new List<QuerySuggestion>();

        if (ms <= _options.ExecutionTimeGreenThresholdMs)
        {
            suggestions.Add(new QuerySuggestion
            {
                Category = "Performance",
                Severity = QueryScore.Green,
                Title = "Fast execution time",
                Recommendation = $"Query completed in {ms:F1}ms which is within the optimal range (<{_options.ExecutionTimeGreenThresholdMs}ms). " +
                                 "This query is performing well from a latency perspective."
            });
            return (QueryScore.Green, suggestions);
        }

        if (ms <= _options.ExecutionTimeYellowThresholdMs)
        {
            var rootCause = DiagnoseRootCause(profiledQuery);
            suggestions.Add(new QuerySuggestion
            {
                Category = "Performance",
                Severity = QueryScore.Yellow,
                Title = $"Moderate execution time: {ms:F0}ms",
                Recommendation = $"Query took {ms:F0}ms (optimal threshold: <{_options.ExecutionTimeGreenThresholdMs}ms). " +
                                 "Why this matters: queries above {_options.ExecutionTimeGreenThresholdMs}ms add noticeable latency to API responses. " +
                                 "Under load, this compounds — if 10 requests/sec each take {ms:F0}ms of DB time, " +
                                 "your connection pool spends significant time on this query. " +
                                 "Common causes: missing index on WHERE/JOIN columns, scanning too many rows, " +
                                 "or complex JOINs without covering indexes." + rootCause
            });
            return (QueryScore.Yellow, suggestions);
        }

        {
            var rootCause = DiagnoseRootCause(profiledQuery);
            suggestions.Add(new QuerySuggestion
            {
                Category = "Performance",
                Severity = QueryScore.Red,
                Title = $"Slow query: {ms:F0}ms",
                Recommendation = $"Query took {ms:F0}ms (threshold: {_options.ExecutionTimeYellowThresholdMs}ms). " +
                                 "Why this is critical: slow queries block database connections, increase API response time, " +
                                 "and under concurrent load can exhaust the connection pool causing cascading failures. " +
                                 "A query this slow likely involves one or more of: " +
                                 "(1) Full table scan (access type = ALL) — MySQL reads every row in the table; " +
                                 "(2) Missing index — the WHERE or JOIN columns have no index so MySQL can't efficiently filter; " +
                                 "(3) Large result set — too many rows being fetched without LIMIT; " +
                                 "(4) Lock contention — other transactions may be blocking this query." + rootCause
            });
            return (QueryScore.Red, suggestions);
        }
    }

    private static string DiagnoseRootCause(ProfiledQuery profiledQuery)
    {
        var explain = profiledQuery.ExplainResult;
        if (explain is null) return "";

        return explain switch
        {
            { IsFullTableScan: true } =>
                $" EXPLAIN diagnosis: full table scan detected on '{explain.Table ?? "table"}' (access type: ALL). " +
                "This is the most likely cause — add an index on the WHERE/JOIN columns.",
            { UsesFilesort: true, UsesTemporaryTable: true } =>
                " EXPLAIN diagnosis: both filesort and temporary table detected. " +
                "MySQL is sorting results via an extra pass AND creating a temp table (for GROUP BY/DISTINCT). " +
                "Fix: add a composite index covering WHERE + ORDER BY + GROUP BY columns.",
            { UsesFilesort: true } =>
                " EXPLAIN diagnosis: filesort detected. MySQL cannot use an index for the ORDER BY and must " +
                "sort all qualifying rows in a sort buffer. Add an index matching the ORDER BY columns.",
            { UsesTemporaryTable: true } =>
                " EXPLAIN diagnosis: temporary table creation detected. MySQL is creating a temp table for " +
                "GROUP BY, DISTINCT, or UNION. Add indexes on the GROUP BY columns.",
            { Filtered: < 25 } =>
                $" EXPLAIN diagnosis: low filter efficiency ({explain.Filtered:F0}%). MySQL examines many rows " +
                "via the index but discards most after checking additional WHERE conditions. " +
                "A composite index covering all WHERE columns would improve this.",
            _ => ""
        };
    }
}
