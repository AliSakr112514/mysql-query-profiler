using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Analysis.ScoringRules;

public class IndexUsageScoringRule : IScoringRule
{
    public (QueryScore Score, List<QuerySuggestion> Suggestions) Evaluate(ProfiledQuery profiledQuery)
    {
        var suggestions = new List<QuerySuggestion>();
        var explain = profiledQuery.ExplainResult;

        if (explain is null)
            return (QueryScore.Green, suggestions);

        var worstScore = QueryScore.Green;

        var tables = new List<ExplainResult> { explain };
        tables.AddRange(explain.NestedTables);


        foreach (var table in tables)
        {
            if (table.Table is null) continue;

            // === Full Table Scan (ALL) ===
            if (table.IsFullTableScan)
            {
                var rowsInfo = table.RowsExamined.HasValue ? $" MySQL estimates it will read ~{table.RowsExamined:N0} rows." : "";
                var possibleKeysAdvice = table.PossibleKeys != null
                    ? $" MySQL identified possible keys ({table.PossibleKeys}) but rejected them — this often means " +
                      "the index is not selective enough or table statistics are stale. " +
                      $"Try: ANALYZE TABLE {table.Table}; to refresh statistics, which may change the optimizer's decision. "
                    : $" No indexes exist that could help this query. " +
                      $"Run: ALTER TABLE {table.Table} ADD INDEX idx_<column> (<your_where_column>); ";
                suggestions.Add(new QuerySuggestion
                {
                    Category = "Index Usage",
                    Severity = QueryScore.Red,
                    Title = $"Full table scan on '{table.Table}'",
                    Recommendation = $"Access type is 'ALL' — MySQL is reading every single row in table '{table.Table}' " +
                                     $"to find matching results.{rowsInfo} " +
                                     "Why this is bad: a full table scan means MySQL loads the entire table from disk into memory " +
                                     "(or scans it on disk), checking each row against your WHERE condition. " +
                                     "As the table grows, this gets linearly slower. A table with 1M rows takes ~1000x longer than 1K rows. " +
                                     possibleKeysAdvice +
                                     "For compound conditions (WHERE a = ? AND b = ?), create a composite index: " +
                                     $"ALTER TABLE {table.Table} ADD INDEX idx_a_b (a, b). " +
                                     "Column ordering: equality conditions first, range conditions last."
                });
                worstScore = QueryScore.Red;
                continue;
            }

            // === No Key Used ===
            if (table.KeyUsed is null && table.AccessType is not ("system" or "const"))
            {
                suggestions.Add(new QuerySuggestion
                {
                    Category = "Index Usage",
                    Severity = QueryScore.Red,
                    Title = $"No index used on '{table.Table}'",
                    Recommendation = $"MySQL chose not to use any index on table '{table.Table}' " +
                                     (table.PossibleKeys != null
                                         ? $"even though possible keys exist ({table.PossibleKeys}). " +
                                           "This usually means the query optimizer estimated a full scan would be faster — " +
                                           "often because the table is small, or the index is not selective enough " +
                                           "(too many rows match the condition). "
                                         : "and no possible keys were identified. " +
                                           "This means no index exists that could help this query. ") +
                                     "Fix: ensure indexes exist on columns in your WHERE, JOIN ON, and ORDER BY clauses."
                });
                if (worstScore < QueryScore.Red) worstScore = QueryScore.Red;
                continue;
            }

            // === Full Index Scan ===
            if (table.AccessType is "index")
            {
                suggestions.Add(new QuerySuggestion
                {
                    Category = "Index Usage",
                    Severity = QueryScore.Yellow,
                    Title = $"Full index scan on '{table.Table}'",
                    Recommendation = $"Access type is 'index' — MySQL is scanning the entire index of table '{table.Table}' " +
                                     "rather than seeking directly to matching rows. " +
                                     "Why this is suboptimal: while faster than a full table scan (the index is smaller than the full row data), " +
                                     "MySQL is still reading every entry in the index. " +
                                     "This often happens when the query needs all rows but only columns covered by the index, " +
                                     "or when the ORDER BY matches the index order but there's no WHERE filter. " +
                                     "Fix: add a WHERE clause to narrow results, or create a more specific index " +
                                     "that lets MySQL seek directly (ref or range access)."
                });
                if (worstScore < QueryScore.Yellow) worstScore = QueryScore.Yellow;
                continue;
            }

            // === Good access types ===
            if (table.AccessType is "const" or "system")
            {
                suggestions.Add(new QuerySuggestion
                {
                    Category = "Index Usage",
                    Severity = QueryScore.Green,
                    Title = $"Optimal access on '{table.Table}' (const lookup)",
                    Recommendation = $"Access type is '{table.AccessType}' — MySQL matched at most one row using a PRIMARY KEY " +
                                     "or UNIQUE index. This is the fastest possible access method. The row is read once during " +
                                     "optimization and treated as a constant for the rest of the query."
                });
            }
            else if (table.AccessType is "eq_ref")
            {
                suggestions.Add(new QuerySuggestion
                {
                    Category = "Index Usage",
                    Severity = QueryScore.Green,
                    Title = $"Excellent join on '{table.Table}' (eq_ref)",
                    Recommendation = $"Access type is 'eq_ref' — MySQL reads exactly one row from '{table.Table}' " +
                                     $"for each combination from the previous table, using a PRIMARY KEY or UNIQUE index" +
                                     (table.KeyUsed != null ? $" (key: {table.KeyUsed})" : "") + ". " +
                                     "This is the best join type after const. It means the join column has a unique index " +
                                     "and MySQL can find the matching row in O(1) time."
                });
            }
            else if (table.AccessType is "ref")
            {
                var refInfo = table.RowsExamined.HasValue && table.RowsExamined > 100
                    ? $" However, ~{table.RowsExamined:N0} rows match per lookup — if this is high, consider a more selective index."
                    : "";
                suggestions.Add(new QuerySuggestion
                {
                    Category = "Index Usage",
                    Severity = QueryScore.Green,
                    Title = $"Good index lookup on '{table.Table}' (ref)",
                    Recommendation = $"Access type is 'ref' — MySQL uses index '{table.KeyUsed ?? "unknown"}' on table '{table.Table}' " +
                                     "to find matching rows. This is a good non-unique index lookup — MySQL seeks the index B-tree " +
                                     "to the matching value and reads all rows with that value." + refInfo
                });
            }
            else if (table.AccessType is "range")
            {
                suggestions.Add(new QuerySuggestion
                {
                    Category = "Index Usage",
                    Severity = QueryScore.Green,
                    Title = $"Index range scan on '{table.Table}'",
                    Recommendation = $"Access type is 'range' — MySQL uses index '{table.KeyUsed ?? "unknown"}' to scan a range of rows " +
                                     $"(e.g. BETWEEN, >, <, IN) on table '{table.Table}'. " +
                                     "This is efficient as MySQL only reads the relevant portion of the index. " +
                                     (table.RowsExamined.HasValue ? $"Estimated rows in range: ~{table.RowsExamined:N0}. " : "") +
                                     "The wider the range, the more rows scanned — consider narrowing your filter if this is slow."
                });
            }
        }

        // === Filesort ===
        if (explain.UsesFilesort)
        {
            suggestions.Add(new QuerySuggestion
            {
                Category = "Sorting",
                Severity = QueryScore.Yellow,
                Title = "MySQL is performing a filesort",
                Recommendation = "MySQL cannot use an index to produce the requested sort order and must perform an extra sorting pass. " +
                                 "Why this is costly: MySQL copies the result rows into a sort buffer (in memory or on disk if large), " +
                                 "sorts them, then returns the sorted results. For large result sets, this adds significant CPU and I/O overhead. " +
                                 "The name 'filesort' is misleading — it doesn't always go to disk, but it's always an extra step. " +
                                 "Fix: create an index that matches your ORDER BY columns in the same order. " +
                                 "For 'ORDER BY created_at DESC', an index on (created_at) allows MySQL to read rows in sorted order directly. " +
                                 "If you have a WHERE + ORDER BY, a composite index like (where_col, order_col) is ideal."
            });
            if (worstScore < QueryScore.Yellow) worstScore = QueryScore.Yellow;
        }

        // === Temporary Table ===
        if (explain.UsesTemporaryTable)
        {
            suggestions.Add(new QuerySuggestion
            {
                Category = "Temporary Table",
                Severity = QueryScore.Yellow,
                Title = "MySQL is creating a temporary table",
                Recommendation = "MySQL needs to create a temporary table to process this query, typically for GROUP BY, " +
                                 "DISTINCT, UNION, or complex ORDER BY operations. " +
                                 "Why this is costly: temporary tables consume memory (or disk if too large for the tmp_table_size buffer). " +
                                 "Each request that triggers this query creates and destroys a temp table. " +
                                 "Under concurrent load, this multiplies memory usage and can cause disk I/O. " +
                                 "Fix: (1) ensure GROUP BY columns are indexed; " +
                                 "(2) avoid SELECT DISTINCT on large result sets — use a more specific WHERE instead; " +
                                 "(3) if using UNION, consider UNION ALL if you don't need deduplication."
            });
            if (worstScore < QueryScore.Yellow) worstScore = QueryScore.Yellow;
        }

        // === Low Filtered Percentage ===
        foreach (var table in tables)
        {
            if (table.Filtered.HasValue && table.Filtered < 25 && table.RowsExamined is > 100)
            {
                suggestions.Add(new QuerySuggestion
                {
                    Category = "Filtering Efficiency",
                    Severity = QueryScore.Yellow,
                    Title = $"Low filter rate on '{table.Table}': {table.Filtered:F1}%",
                    Recommendation = $"Only {table.Filtered:F1}% of the ~{table.RowsExamined:N0} rows examined from '{table.Table}' " +
                                     "actually match the query conditions. The remaining rows are read from the index/table but then discarded. " +
                                     "Why this is wasteful: MySQL does the work of reading and evaluating rows that don't end up in your result. " +
                                     $"In this case, ~{(long)(table.RowsExamined.Value * (1 - table.Filtered.Value / 100)):N0} rows are read for nothing. " +
                                     "Fix: add a composite index that includes both the lookup column AND the filter column, " +
                                     "so MySQL can filter during the index scan rather than after."
                });
                if (worstScore < QueryScore.Yellow) worstScore = QueryScore.Yellow;
            }
        }

        return (worstScore, suggestions);
    }
}
