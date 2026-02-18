using System.Text.RegularExpressions;
using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Analysis.ScoringRules;

/// <summary>
/// Smart SQL pattern analyzer that detects common anti-patterns and missed optimization
/// opportunities by cross-referencing raw SQL text with EXPLAIN output.
/// Based on official MySQL 8.0 documentation.
/// </summary>
public class SmartQueryAdvisorRule : IScoringRule
{
    // Pre-compiled regex patterns (static readonly for performance)
    private static readonly Regex SelectStarPattern = new(
        @"\bSELECT\s+(?:\w+\.)?\*\s+FROM\s+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FunctionOnColumnPattern = new(
        @"\bWHERE\b.*?\b(YEAR|MONTH|DAY|DATE|HOUR|MINUTE|SECOND|UPPER|LOWER|TRIM|SUBSTRING|LEFT|RIGHT|CONCAT|CAST|CONVERT|IFNULL|COALESCE)\s*\(",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex LeadingWildcardLikePattern = new(
        @"\bLIKE\s+['""]%",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OrConditionPattern = new(
        @"\bWHERE\b.*?\b(\w+)\s*=\s*\S+\s+OR\s+(\w+)\s*=",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex SubqueryInPattern = new(
        @"\bIN\s*\(\s*SELECT\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LargeInListPattern = new(
        @"\bIN\s*\((?:[^()]*,){9,}",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DistinctPattern = new(
        @"\bSELECT\s+DISTINCT\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OrderByLimitPattern = new(
        @"\bORDER\s+BY\b.*\bLIMIT\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex OrderByColumnsPattern = new(
        @"\bORDER\s+BY\s+([\w`.]+(?:\s+(?:ASC|DESC))?(?:\s*,\s*[\w`.]+(?:\s+(?:ASC|DESC))?)*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FromTablePattern = new(
        @"\bFROM\s+`?(\w+)`?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WhereAndPattern = new(
        @"\bAND\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public (QueryScore Score, List<QuerySuggestion> Suggestions) Evaluate(ProfiledQuery profiledQuery)
    {
        var suggestions = new List<QuerySuggestion>();
        var worstScore = QueryScore.Green;
        var sql = profiledQuery.CapturedQuery.Sql;
        var explain = profiledQuery.ExplainResult;

        DetectSelectStar(sql, explain, suggestions, ref worstScore);
        DetectFunctionOnColumn(sql, explain, suggestions, ref worstScore);
        DetectLeadingWildcardLike(sql, explain, suggestions, ref worstScore);
        DetectOrPreventingIndex(sql, explain, suggestions, ref worstScore);
        DetectSubqueryToJoinRewrite(sql, explain, suggestions, ref worstScore);
        DetectLargeInList(sql, suggestions, ref worstScore);
        DetectRedundantDistinct(sql, explain, suggestions, ref worstScore);
        DetectOrderByLimitWithoutIndex(sql, explain, suggestions, ref worstScore);
        DetectMissingCoveringIndex(explain, suggestions, ref worstScore);
        DetectImplicitTypeConversion(explain, suggestions, ref worstScore);
        DetectMissingCompositeIndex(sql, explain, suggestions, ref worstScore);

        return (worstScore, suggestions);
    }

    // =====================================================================
    // 1. SELECT * Detection
    // MySQL docs: prevents covering index (Extra: Using index), forces
    // clustered index secondary lookup for every row.
    // =====================================================================
    private static void DetectSelectStar(string sql, ExplainResult? explain,
        List<QuerySuggestion> suggestions, ref QueryScore worstScore)
    {
        if (!SelectStarPattern.IsMatch(sql)) return;

        var tableName = ExtractMainTable(sql) ?? "the table";
        var severity = explain is { IsFullTableScan: true } ? QueryScore.Red : QueryScore.Yellow;

        suggestions.Add(new QuerySuggestion
        {
            Category = "SQL Anti-Pattern",
            Severity = severity,
            Title = "SELECT * fetches all columns unnecessarily",
            Recommendation =
                $"This query uses SELECT * which retrieves every column from '{tableName}'. " +
                "MySQL internals impact: (1) InnoDB must read the full row from the clustered index (primary key B-tree), " +
                "even if you only need 2-3 columns. (2) If a covering index exists for the needed columns, SELECT * " +
                "prevents MySQL from using an 'index-only scan' (Extra: 'Using index'), forcing a secondary " +
                "lookup to the clustered index for each row. (3) More data transferred over the network and more memory " +
                "consumed by EF Core's object materializer. " +
                "Fix: Use .Select(x => new { x.Id, x.Name }) in EF Core to project only needed columns. " +
                $"Example: Instead of db.{tableName}.Where(...).ToList(), use " +
                $"db.{tableName}.Where(...).Select(x => new {{ x.Id, x.Name }}).ToList()."
        });

        if (severity > worstScore) worstScore = severity;
    }

    // =====================================================================
    // 2. Function on Indexed Column (Non-SARGable Predicates)
    // MySQL docs: B-tree index stores original values. Wrapping a column in
    // a function (YEAR, UPPER, etc.) prevents the optimizer from mapping
    // function output back to index entries → full scan.
    // =====================================================================
    private static void DetectFunctionOnColumn(string sql, ExplainResult? explain,
        List<QuerySuggestion> suggestions, ref QueryScore worstScore)
    {
        var match = FunctionOnColumnPattern.Match(sql);
        if (!match.Success) return;

        var functionName = match.Groups[1].Value.ToUpperInvariant();
        var severity = explain is { IsFullTableScan: true } or { KeyUsed: null }
            ? QueryScore.Red
            : QueryScore.Yellow;

        var rewriteExample = functionName switch
        {
            "YEAR" => "Instead of WHERE YEAR(created_at) = 2024, use: " +
                      "WHERE created_at >= '2024-01-01' AND created_at < '2025-01-01'",
            "MONTH" => "Instead of WHERE MONTH(col) = 6, use: " +
                       "WHERE col >= '2024-06-01' AND col < '2024-07-01'",
            "DATE" => "Instead of WHERE DATE(created_at) = '2024-01-15', use: " +
                      "WHERE created_at >= '2024-01-15' AND created_at < '2024-01-16'",
            "DAY" => "Instead of WHERE DAY(col) = 15, use a range-based approach on the full date column",
            "UPPER" or "LOWER" => "Instead of WHERE UPPER(name) = 'JOHN', use a case-insensitive " +
                                   "collation (utf8mb4_general_ci) on the column, or create a functional index (MySQL 8.0.13+): " +
                                   "ALTER TABLE t ADD INDEX idx_lower ((LOWER(name)))",
            "TRIM" => "Instead of WHERE TRIM(col) = 'value', store pre-trimmed values or use a generated column",
            _ => $"Rewrite to avoid wrapping the column in {functionName}() — use range conditions or a functional index (MySQL 8.0.13+)"
        };

        suggestions.Add(new QuerySuggestion
        {
            Category = "SQL Anti-Pattern",
            Severity = severity,
            Title = $"Function {functionName}() on column prevents index usage",
            Recommendation =
                $"Detected {functionName}() applied to a column in the WHERE clause. " +
                "MySQL internals: when you wrap a column in a function, MySQL cannot use the B-tree index on that column " +
                "because the index stores the original values, not the function output. This forces MySQL to read every " +
                "row and apply the function, turning a potential index seek into a full scan. " +
                $"{rewriteExample}. " +
                "This transforms the condition into a range scan (access type: range) which efficiently traverses the B-tree. " +
                "MySQL 8.0.13+ also supports functional indexes: CREATE INDEX idx ON t((YEAR(col)))."
        });

        if (severity > worstScore) worstScore = severity;
    }

    // =====================================================================
    // 3. Leading Wildcard LIKE
    // MySQL docs: B-tree sorted left-to-right. LIKE '%text' cannot use the
    // index because MySQL would need to check every entry.
    // Only LIKE 'prefix%' can use a range scan.
    // =====================================================================
    private static void DetectLeadingWildcardLike(string sql, ExplainResult? explain,
        List<QuerySuggestion> suggestions, ref QueryScore worstScore)
    {
        if (!LeadingWildcardLikePattern.IsMatch(sql)) return;

        var severity = explain is { IsFullTableScan: true } or { KeyUsed: null }
            ? QueryScore.Red
            : QueryScore.Yellow;

        var tableName = explain?.Table ?? ExtractMainTable(sql) ?? "the table";

        suggestions.Add(new QuerySuggestion
        {
            Category = "SQL Anti-Pattern",
            Severity = severity,
            Title = "Leading wildcard in LIKE prevents index usage",
            Recommendation =
                "Detected LIKE '%...' pattern with a leading wildcard. " +
                "MySQL internals: a B-tree index sorts values left-to-right, so MySQL can efficiently seek to " +
                "'LIKE \"abc%\"' in the B-tree, but cannot use the index for '%abc' because it would need to " +
                "scan every entry in the index. This forces a full table or full index scan. " +
                $"Alternatives for '{tableName}': " +
                "(1) Use MySQL FULLTEXT index: ALTER TABLE " + tableName + " ADD FULLTEXT(column); " +
                "then query with: SELECT * FROM " + tableName + " WHERE MATCH(column) AGAINST('search term' IN BOOLEAN MODE). " +
                "(2) If searching for suffixes, store a reversed copy: " +
                "ALTER TABLE " + tableName + " ADD col_reversed VARCHAR(255) AS (REVERSE(col)) STORED, ADD INDEX(col_reversed). " +
                "(3) Use trailing wildcard 'prefix%' which CAN use a B-tree index range scan. " +
                "(4) For complex text search patterns, consider an external search engine."
        });

        if (severity > worstScore) worstScore = severity;
    }

    // =====================================================================
    // 4. OR Condition Preventing Index Usage
    // MySQL docs: OR on different columns often prevents efficient index
    // usage. MySQL may use index_merge (intersect/union), but often falls
    // back to a full scan because a single B-tree can only be traversed
    // for one column at a time.
    // =====================================================================
    private static void DetectOrPreventingIndex(string sql, ExplainResult? explain,
        List<QuerySuggestion> suggestions, ref QueryScore worstScore)
    {
        var match = OrConditionPattern.Match(sql);
        if (!match.Success) return;

        var col1 = match.Groups[1].Value;
        var col2 = match.Groups[2].Value;

        // If same column, OR is fine (e.g. WHERE status = 'a' OR status = 'b' → IN)
        if (string.Equals(col1, col2, StringComparison.OrdinalIgnoreCase)) return;

        // If MySQL already uses index_merge, the optimizer handled it
        if (explain?.AccessType == "index_merge") return;

        var severity = explain is { IsFullTableScan: true } ? QueryScore.Red : QueryScore.Yellow;
        var tableName = explain?.Table ?? ExtractMainTable(sql) ?? "the table";

        suggestions.Add(new QuerySuggestion
        {
            Category = "SQL Anti-Pattern",
            Severity = severity,
            Title = "OR condition on different columns may prevent index usage",
            Recommendation =
                $"Detected OR between different columns ('{col1}', '{col2}'). " +
                "MySQL internals: the optimizer can sometimes use 'index_merge' (merge results from two separate index lookups), " +
                "but this is often slower than a single index scan and frequently MySQL falls back to a full table scan. " +
                "A single B-tree index can only be traversed for one column at a time. " +
                $"Fix: Rewrite using UNION ALL, which lets MySQL use the best index for each branch: " +
                $"SELECT * FROM {tableName} WHERE {col1} = ? " +
                $"UNION ALL SELECT * FROM {tableName} WHERE {col2} = ? AND {col1} != ?. " +
                $"Alternatively, create separate indexes on each column: " +
                $"ALTER TABLE {tableName} ADD INDEX idx_{col1} ({col1}); " +
                $"ALTER TABLE {tableName} ADD INDEX idx_{col2} ({col2})."
        });

        if (severity > worstScore) worstScore = severity;
    }

    // =====================================================================
    // 5. Subquery IN → JOIN Rewrite
    // MySQL docs: pre-8.0.16 may execute the inner SELECT once per outer
    // row (DEPENDENT SUBQUERY), making it O(N*M). MySQL 8.0.16+ can
    // auto-optimize some into semi-joins, but not always.
    // =====================================================================
    private static void DetectSubqueryToJoinRewrite(string sql, ExplainResult? explain,
        List<QuerySuggestion> suggestions, ref QueryScore worstScore)
    {
        if (!SubqueryInPattern.IsMatch(sql)) return;

        var severity = QueryScore.Yellow;
        // Check EXPLAIN Extra for dependent subquery indicator
        if (explain?.Extra != null &&
            explain.Extra.Contains("DEPENDENT SUBQUERY", StringComparison.OrdinalIgnoreCase))
            severity = QueryScore.Red;

        suggestions.Add(new QuerySuggestion
        {
            Category = "Query Rewrite",
            Severity = severity,
            Title = "Subquery with IN could be rewritten as JOIN",
            Recommendation =
                "Detected IN (SELECT ...) subquery pattern. " +
                "MySQL internals: depending on the MySQL version and query structure, the optimizer may execute " +
                "the inner SELECT once per outer row (a 'dependent subquery'), resulting in O(N*M) complexity " +
                "where N is outer rows and M is inner rows. MySQL 8.0.16+ can convert some into semi-joins, but not always. " +
                "Fix: Rewrite as an explicit JOIN for guaranteed optimization: " +
                "Instead of: SELECT * FROM orders WHERE user_id IN (SELECT id FROM users WHERE active = 1), " +
                "use: SELECT orders.* FROM orders INNER JOIN users ON orders.user_id = users.id WHERE users.active = 1. " +
                "Or use EXISTS for correlated patterns: " +
                "WHERE EXISTS (SELECT 1 FROM users WHERE users.id = orders.user_id AND users.active = 1). " +
                "In EF Core, prefer navigation properties: db.Orders.Where(o => o.User.Active) — " +
                "EF Core will generate an efficient JOIN automatically."
        });

        if (severity > worstScore) worstScore = severity;
    }

    // =====================================================================
    // 6. Large IN List
    // MySQL docs: large IN lists increase query parsing overhead and
    // optimizer cost. MySQL converts them to sorted arrays and does binary
    // search, but at extreme sizes (1000+) this causes memory pressure.
    // =====================================================================
    private static void DetectLargeInList(string sql,
        List<QuerySuggestion> suggestions, ref QueryScore worstScore)
    {
        if (!LargeInListPattern.IsMatch(sql)) return;

        // Count commas to estimate list size
        var inIndex = sql.IndexOf(" IN ", StringComparison.OrdinalIgnoreCase);
        if (inIndex < 0) inIndex = sql.IndexOf(" IN(", StringComparison.OrdinalIgnoreCase);
        if (inIndex < 0) return;

        var afterIn = sql.Substring(inIndex);
        var parenOpen = afterIn.IndexOf('(');
        if (parenOpen < 0) return;

        var depth = 0;
        var commaCount = 0;
        for (var c = parenOpen; c < afterIn.Length; c++)
        {
            if (afterIn[c] == '(') depth++;
            else if (afterIn[c] == ')') { depth--; if (depth == 0) break; }
            else if (afterIn[c] == ',' && depth == 1) commaCount++;
        }
        var valueCount = commaCount + 1;

        var severity = valueCount > 100 ? QueryScore.Red : QueryScore.Yellow;

        suggestions.Add(new QuerySuggestion
        {
            Category = "SQL Anti-Pattern",
            Severity = severity,
            Title = $"Large IN list with ~{valueCount} values",
            Recommendation =
                $"Detected WHERE ... IN (...) with approximately {valueCount} values. " +
                "MySQL internals: MySQL converts the IN list into a sorted array and performs binary search for each " +
                "comparison, which is efficient for small lists. However, the query parsing and optimization " +
                "overhead grows with list size. Above ~1000 values, you may hit max_allowed_packet limits, " +
                "and the prepared statement parameter count can cause issues. " +
                "Fix: (1) Use a temporary table: INSERT into a temp table, then JOIN. " +
                "(2) In EF Core, batch into chunks of ~500: split the collection and run multiple queries. " +
                "(3) Reconsider the design — a large IN list often indicates you should use a JOIN " +
                "to a source table instead of passing IDs from application code."
        });

        if (severity > worstScore) worstScore = severity;
    }

    // =====================================================================
    // 7. DISTINCT Creating Temporary Table
    // MySQL docs: DISTINCT requires sorting or hashing all result rows for
    // deduplication, which creates a temporary table (in memory or disk).
    // Often masks a bad JOIN that produces unintended duplicates.
    // =====================================================================
    private static void DetectRedundantDistinct(string sql, ExplainResult? explain,
        List<QuerySuggestion> suggestions, ref QueryScore worstScore)
    {
        if (!DistinctPattern.IsMatch(sql)) return;
        // Only flag if MySQL is actually creating a temp table for it
        if (explain is not { UsesTemporaryTable: true }) return;

        suggestions.Add(new QuerySuggestion
        {
            Category = "Query Rewrite",
            Severity = QueryScore.Yellow,
            Title = "DISTINCT creates temporary table for deduplication",
            Recommendation =
                "Detected SELECT DISTINCT with MySQL creating a temporary table for deduplication. " +
                "MySQL internals: DISTINCT requires MySQL to sort or hash ALL result rows to remove duplicates. " +
                "This creates an internal temporary table (in memory if under tmp_table_size, otherwise on disk). " +
                "If the result set contains BLOB/TEXT columns, it always goes to disk. " +
                "Fix: (1) Check if DISTINCT is actually needed — if you're joining tables and getting duplicates, " +
                "fix the JOIN condition or use EXISTS instead of a JOIN that multiplies rows. " +
                "(2) If selecting from a single table with a unique key in the output, DISTINCT is redundant — remove it. " +
                "(3) In EF Core, check for accidental cross-joins from misconfigured navigation properties. " +
                "(4) Use GROUP BY on indexed columns instead, which can use the index for group-by optimization."
        });

        if (QueryScore.Yellow > worstScore) worstScore = QueryScore.Yellow;
    }

    // =====================================================================
    // 8. ORDER BY + LIMIT Without Matching Index
    // MySQL docs: without a matching index, MySQL must fetch ALL qualifying
    // rows, sort them entirely, then return the LIMIT subset. With a
    // matching index, MySQL reads rows already in order and stops at LIMIT.
    // =====================================================================
    private static void DetectOrderByLimitWithoutIndex(string sql, ExplainResult? explain,
        List<QuerySuggestion> suggestions, ref QueryScore worstScore)
    {
        if (explain is not { UsesFilesort: true }) return;
        if (!OrderByLimitPattern.IsMatch(sql)) return;

        var tableName = explain.Table ?? ExtractMainTable(sql) ?? "the table";
        var orderMatch = OrderByColumnsPattern.Match(sql);
        var orderCols = orderMatch.Success ? orderMatch.Groups[1].Value.Trim() : "your ORDER BY columns";

        suggestions.Add(new QuerySuggestion
        {
            Category = "Query Optimization",
            Severity = QueryScore.Yellow,
            Title = "ORDER BY + LIMIT with filesort — missing sort index",
            Recommendation =
                $"This query uses ORDER BY with LIMIT but MySQL must perform a filesort on '{tableName}'. " +
                "MySQL internals: without a matching index, MySQL must: (1) fetch ALL qualifying rows, " +
                "(2) sort them entirely in a sort buffer (or on disk if exceeding sort_buffer_size), " +
                "(3) return only the LIMIT'd subset. If the WHERE matches 100K rows but LIMIT is 10, " +
                "MySQL still sorts all 100K. With a matching index, MySQL reads rows already in sorted order " +
                "and stops after LIMIT rows — O(LIMIT) instead of O(N log N). " +
                $"Fix: Create an index covering both WHERE and ORDER BY: " +
                $"ALTER TABLE {tableName} ADD INDEX idx_sort (where_columns, {orderCols}). " +
                "Put equality WHERE columns first, then ORDER BY columns in the same direction. " +
                "For mixed ASC/DESC ordering, MySQL 8.0+ supports descending indexes: " +
                "ADD INDEX idx (col1 ASC, col2 DESC)."
        });

        if (QueryScore.Yellow > worstScore) worstScore = QueryScore.Yellow;
    }

    // =====================================================================
    // 9. Missing Covering Index
    // MySQL docs: when Extra does NOT show 'Using index', MySQL does a
    // secondary lookup from the secondary index to the clustered index
    // for each row to read the full row data. A covering index that
    // includes all referenced columns eliminates this.
    // =====================================================================
    private static void DetectMissingCoveringIndex(ExplainResult? explain,
        List<QuerySuggestion> suggestions, ref QueryScore worstScore)
    {
        if (explain is null) return;
        if (explain.KeyUsed is null) return;
        if (explain.Filtered is null or >= 50) return;
        if (explain.RowsExamined is null or < 100) return;

        // Already a covering index scan
        if (explain.Extra?.Contains("Using index", StringComparison.OrdinalIgnoreCase) == true
            && explain.Extra?.Contains("Using index condition", StringComparison.OrdinalIgnoreCase) != true)
            return;

        var tableName = explain.Table ?? "the table";

        suggestions.Add(new QuerySuggestion
        {
            Category = "Index Optimization",
            Severity = QueryScore.Yellow,
            Title = $"Consider a covering index on '{tableName}'",
            Recommendation =
                $"MySQL uses index '{explain.KeyUsed}' on '{tableName}' but only {explain.Filtered:F1}% of " +
                $"the ~{explain.RowsExamined:N0} rows examined pass the full WHERE filter. " +
                "MySQL internals: after finding candidate rows via the secondary index, MySQL performs a " +
                "'bookmark lookup' (also called 'clustered index lookup') for each row to read the full row data " +
                "and evaluate remaining WHERE conditions. Each lookup is a random I/O operation — with " +
                $"~{(long)(explain.RowsExamined.Value * (1 - explain.Filtered.Value / 100)):N0} wasted lookups, this adds significant overhead. " +
                $"Fix: Create a covering index that includes ALL columns referenced in WHERE, SELECT, and ORDER BY: " +
                $"ALTER TABLE {tableName} ADD INDEX idx_covering ({explain.KeyUsed}_cols, filter_cols, select_cols). " +
                "A covering index lets MySQL answer the entire query from the index alone (Extra: 'Using index'), " +
                "eliminating the expensive clustered index lookups."
        });

        if (QueryScore.Yellow > worstScore) worstScore = QueryScore.Yellow;
    }

    // =====================================================================
    // 10. Implicit Type Conversion
    // MySQL docs: "For comparisons of a string column with a number, MySQL
    // cannot use an index on the column to look up the value quickly."
    // Manifests as: index IS used (ref/range) but filtered% is very low
    // because MySQL converts every value for comparison.
    // =====================================================================
    private static void DetectImplicitTypeConversion(ExplainResult? explain,
        List<QuerySuggestion> suggestions, ref QueryScore worstScore)
    {
        if (explain is null) return;
        if (explain.AccessType is not ("ref" or "range" or "ref_or_null")) return;
        if (explain.Filtered is null or >= 15) return;
        if (explain.KeyUsed is null) return;
        if (explain.RowsExamined is null or < 50) return;

        var tableName = explain.Table ?? "the table";

        suggestions.Add(new QuerySuggestion
        {
            Category = "Potential Issue",
            Severity = QueryScore.Yellow,
            Title = $"Possible implicit type conversion on '{tableName}'",
            Recommendation =
                $"MySQL uses index '{explain.KeyUsed}' on '{tableName}' but only {explain.Filtered:F1}% of " +
                $"~{explain.RowsExamined:N0} rows pass the filter — this is unusually low for an indexed lookup. " +
                "One common cause is implicit type conversion. MySQL docs state: 'For comparisons of a string column " +
                "with a number, MySQL cannot use an index on the column to look up the value quickly.' " +
                "For example, WHERE varchar_col = 123 (comparing string to int) causes MySQL to convert each row's " +
                "value, making the index filter return many false-positive candidates. " +
                "Fix: (1) Ensure parameter types match column types in C# (use string for VARCHAR, int for INT). " +
                "(2) In EF Core, verify .HasColumnType() in your model matches the actual database column type. " +
                "(3) Debug with: run the query in MySQL Workbench and check SHOW WARNINGS — MySQL reports implicit conversions."
        });

        if (QueryScore.Yellow > worstScore) worstScore = QueryScore.Yellow;
    }

    // =====================================================================
    // 11. Missing Composite Index
    // MySQL docs: a single-column index filters on one condition only.
    // Remaining conditions are checked in the 'Using where' phase after
    // reading the full row. A composite index filters all conditions at
    // the index level.
    // =====================================================================
    private static void DetectMissingCompositeIndex(string sql, ExplainResult? explain,
        List<QuerySuggestion> suggestions, ref QueryScore worstScore)
    {
        if (explain is null) return;
        if (explain.KeyUsed is null) return;
        if (explain.Filtered is null or >= 70) return;
        if (explain.RowsExamined is null or < 50) return;

        // Count WHERE conditions (rough approximation)
        var whereIndex = sql.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase);
        if (whereIndex < 0) return;

        var whereClause = sql.Substring(whereIndex);
        // Stop at ORDER BY / GROUP BY / LIMIT to avoid false positives
        var endIndex = whereClause.IndexOf("ORDER BY", StringComparison.OrdinalIgnoreCase);
        if (endIndex < 0) endIndex = whereClause.IndexOf("GROUP BY", StringComparison.OrdinalIgnoreCase);
        if (endIndex < 0) endIndex = whereClause.IndexOf("LIMIT", StringComparison.OrdinalIgnoreCase);
        if (endIndex > 0) whereClause = whereClause.Substring(0, endIndex);

        var andCount = WhereAndPattern.Matches(whereClause).Count;
        if (andCount < 1) return; // Need at least 2 conditions (1 AND = 2 conditions)

        var tableName = explain.Table ?? "the table";

        suggestions.Add(new QuerySuggestion
        {
            Category = "Index Optimization",
            Severity = QueryScore.Yellow,
            Title = $"Consider a composite index on '{tableName}'",
            Recommendation =
                $"MySQL uses index '{explain.KeyUsed}' on '{tableName}' but the WHERE clause has {andCount + 1} conditions " +
                $"and only {explain.Filtered:F1}% of index-matched rows pass all filters. " +
                "MySQL internals: a single-column index can only filter on one condition at the index level. " +
                "For remaining conditions, MySQL reads the full row from the clustered index and evaluates them " +
                "in the 'Using where' phase — reading and discarding rows wastes I/O. " +
                $"Fix: ALTER TABLE {tableName} ADD INDEX idx_composite (col1, col2, col3). " +
                "Column ordering rules: (1) equality conditions (=) first — order among these doesn't matter for filtering; " +
                "(2) range condition (>, <, BETWEEN) last — only ONE range column per query can use the index; " +
                "(3) ORDER BY columns after the range column. " +
                "Put the most selective column (fewest matching rows) first for best performance."
        });

        if (QueryScore.Yellow > worstScore) worstScore = QueryScore.Yellow;
    }

    // =====================================================================
    // Helper: extract the main table name from a FROM clause
    // =====================================================================
    private static string? ExtractMainTable(string sql)
    {
        var match = FromTablePattern.Match(sql);
        return match.Success ? match.Groups[1].Value : null;
    }
}
