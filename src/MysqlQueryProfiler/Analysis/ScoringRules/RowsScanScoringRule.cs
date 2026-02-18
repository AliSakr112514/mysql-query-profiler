using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.Profiling;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Analysis.ScoringRules;

public class RowsScanScoringRule : IScoringRule
{
    private readonly QueryProfilerOptions _options;

    public RowsScanScoringRule(IOptions<QueryProfilerOptions> options)
    {
        _options = options.Value;
    }

    public (QueryScore Score, List<QuerySuggestion> Suggestions) Evaluate(ProfiledQuery profiledQuery)
    {
        var suggestions = new List<QuerySuggestion>();
        var explain = profiledQuery.ExplainResult;

        if (explain is null)
            return (QueryScore.Green, suggestions);

        var totalRowsExamined = GetTotalRowsExamined(explain);
        var rowsReturned = profiledQuery.Metrics.RowsReturned;

        if (totalRowsExamined > _options.RowsExaminedYellowThreshold)
        {
            var coveringHint = explain.KeyUsed != null && explain.Filtered is < 50
                ? $" Note: MySQL uses index '{explain.KeyUsed}' but only {explain.Filtered:F0}% of rows pass the filter. " +
                  "A covering index that includes all WHERE, SELECT, and ORDER BY columns would let MySQL filter entirely " +
                  "at the index level (Extra: 'Using index') and eliminate expensive clustered index lookups."
                : "";
            suggestions.Add(new QuerySuggestion
            {
                Category = "Row Scanning",
                Severity = QueryScore.Red,
                Title = $"Excessive rows examined: ~{totalRowsExamined:N0}",
                Recommendation = $"MySQL estimates it will examine ~{totalRowsExamined:N0} rows to execute this query " +
                                 $"(threshold: {_options.RowsExaminedYellowThreshold:N0}). " +
                                 (rowsReturned > 0
                                     ? $"Only {rowsReturned:N0} rows are returned — that's a {totalRowsExamined / (double)rowsReturned:F0}:1 read-to-return ratio. "
                                     : "") +
                                 "Why this is critical: each row examined means MySQL reads data from the buffer pool (memory) " +
                                 "or disk, evaluates the row against your conditions, and discards non-matching rows. " +
                                 "At this scale, the query puts heavy load on the I/O subsystem and CPU. " +
                                 "Fix: (1) add an index on your WHERE columns to eliminate rows early; " +
                                 "(2) if joining, ensure the joined column is indexed; " +
                                 "(3) add LIMIT if you only need a subset of results; " +
                                 "(4) consider partitioning the table if it's very large." + coveringHint
            });
            return (QueryScore.Red, suggestions);
        }

        if (totalRowsExamined > _options.RowsExaminedGreenThreshold)
        {
            suggestions.Add(new QuerySuggestion
            {
                Category = "Row Scanning",
                Severity = QueryScore.Yellow,
                Title = $"Moderate rows examined: ~{totalRowsExamined:N0}",
                Recommendation = $"MySQL examines ~{totalRowsExamined:N0} rows " +
                                 $"(optimal: <{_options.RowsExaminedGreenThreshold:N0}). " +
                                 "While not critical, this means MySQL reads a significant number of rows. " +
                                 "As data grows, this will get slower proportionally. " +
                                 "Consider adding more selective indexes to reduce the scan."
            });
            return (QueryScore.Yellow, suggestions);
        }

        // Check scan ratio
        var ratio = profiledQuery.Metrics.RowsScanRatio;
        if (ratio is null)
        {
            if (totalRowsExamined <= _options.RowsExaminedGreenThreshold && totalRowsExamined > 0)
            {
                suggestions.Add(new QuerySuggestion
                {
                    Category = "Row Scanning",
                    Severity = QueryScore.Green,
                    Title = $"Efficient row scan: ~{totalRowsExamined:N0} rows",
                    Recommendation = $"MySQL examines ~{totalRowsExamined:N0} rows which is within the optimal range. " +
                                     "The query is efficiently using indexes to limit the amount of data MySQL needs to read."
                });
            }
            return (QueryScore.Green, suggestions);
        }

        if (ratio > _options.RowsScanRatioYellowThreshold)
        {
            var coveringHint = explain.KeyUsed != null && explain.Filtered is < 50
                ? $" The index '{explain.KeyUsed}' narrows candidates but {100 - explain.Filtered:F0}% are discarded after reading full rows. " +
                  "A covering index including all WHERE + SELECT columns would eliminate these wasted reads."
                : "";
            suggestions.Add(new QuerySuggestion
            {
                Category = "Row Scanning",
                Severity = QueryScore.Red,
                Title = $"Very poor scan efficiency: {ratio:F1}:1 ratio",
                Recommendation = $"MySQL examines {ratio:F1}x more rows than it returns " +
                                 $"(~{totalRowsExamined:N0} examined, {rowsReturned:N0} returned). " +
                                 "Why this is bad: imagine reading an entire phone book to find 3 people — " +
                                 "that's what MySQL is doing. It reads rows, checks them, and throws most away. " +
                                 "The ideal ratio is close to 1:1 (read only what you need). " +
                                 "Fix: add an index that matches your WHERE clause so MySQL can jump directly " +
                                 "to the matching rows instead of scanning through non-matching ones." + coveringHint
            });
            return (QueryScore.Red, suggestions);
        }

        if (ratio > _options.RowsScanRatioGreenThreshold)
        {
            suggestions.Add(new QuerySuggestion
            {
                Category = "Row Scanning",
                Severity = QueryScore.Yellow,
                Title = $"Moderate scan efficiency: {ratio:F1}:1 ratio",
                Recommendation = $"MySQL examines {ratio:F1}x more rows than it returns. " +
                                 "Some overhead is normal (especially with range scans or JOINs), " +
                                 "but a ratio above {_options.RowsScanRatioGreenThreshold}:1 suggests room for improvement. " +
                                 "A more selective index or an additional WHERE filter could reduce wasted reads."
            });
            return (QueryScore.Yellow, suggestions);
        }

        suggestions.Add(new QuerySuggestion
        {
            Category = "Row Scanning",
            Severity = QueryScore.Green,
            Title = "Good scan efficiency",
            Recommendation = $"MySQL examines approximately {totalRowsExamined:N0} rows to return {rowsReturned:N0} — " +
                             $"a {ratio:F1}:1 ratio which is efficient. The query is well-indexed."
        });
        return (QueryScore.Green, suggestions);
    }

    private static long GetTotalRowsExamined(ExplainResult explain)
    {
        var total = explain.RowsExamined ?? 0;
        foreach (var nested in explain.NestedTables)
        {
            total += nested.RowsExamined ?? 0;
        }
        return total;
    }
}
