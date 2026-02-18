using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Analysis.ScoringRules;

public class MemoryAllocationScoringRule : IScoringRule
{
    public (QueryScore Score, List<QuerySuggestion> Suggestions) Evaluate(ProfiledQuery profiledQuery)
    {
        var suggestions = new List<QuerySuggestion>();
        var explain = profiledQuery.ExplainResult;
        var rowsExamined = explain?.RowsExamined;

        if (rowsExamined is null or < 50000)
            return (QueryScore.Green, suggestions);

        if (rowsExamined < 500000)
        {
            suggestions.Add(new QuerySuggestion
            {
                Category = "Memory Impact",
                Severity = QueryScore.Yellow,
                Title = $"High row volume may increase memory usage: ~{rowsExamined:N0} rows",
                Recommendation = $"This query examines ~{rowsExamined:N0} rows. " +
                                 "Why this affects memory: EF Core materializes each row into a .NET object on the heap. " +
                                 $"With ~{rowsExamined:N0} rows, this allocates thousands of objects that the garbage collector " +
                                 "must later clean up. If the entity has navigation properties, the memory footprint multiplies. " +
                                 "Fix: (1) use pagination (Skip/Take) to limit results; " +
                                 "(2) use .Select() to project only needed columns (smaller objects); " +
                                 "(3) use .AsNoTracking() (you already have this) to avoid change tracker overhead; " +
                                 "(4) consider streaming with .AsAsyncEnumerable() for processing large datasets."
            });
            return (QueryScore.Yellow, suggestions);
        }

        suggestions.Add(new QuerySuggestion
        {
            Category = "Memory Impact",
            Severity = QueryScore.Red,
            Title = $"Very high row volume — memory risk: ~{rowsExamined:N0} rows",
            Recommendation = $"This query examines ~{rowsExamined:N0} rows. " +
                             "Why this is dangerous: loading hundreds of thousands of rows into memory at once can cause " +
                             "large Gen 2 garbage collections (which pause all threads), excessive memory allocation " +
                             "(potentially hundreds of MB), and in extreme cases OutOfMemoryException. " +
                             "Each row becomes a .NET object (~100-500 bytes depending on columns), " +
                             $"so ~{rowsExamined:N0} rows could allocate {rowsExamined.Value * 200 / 1024 / 1024:N0}MB+ of memory. " +
                             "Fix: (1) ALWAYS use pagination for user-facing queries; " +
                             "(2) for background processing, use chunked loading (process 1000 rows at a time); " +
                             "(3) use raw SQL with a DataReader for streaming if you must process all rows; " +
                             "(4) question if you really need all these rows — add WHERE filters."
        });
        return (QueryScore.Red, suggestions);
    }
}
