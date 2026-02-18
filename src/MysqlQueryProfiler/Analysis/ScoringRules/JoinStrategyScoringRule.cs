using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Analysis.ScoringRules;

public class JoinStrategyScoringRule : IScoringRule
{
    private static readonly Dictionary<string, QueryScore> AccessTypeScores = new(StringComparer.OrdinalIgnoreCase)
    {
        ["system"] = QueryScore.Green,
        ["const"] = QueryScore.Green,
        ["eq_ref"] = QueryScore.Green,
        ["ref"] = QueryScore.Green,
        ["fulltext"] = QueryScore.Green,
        ["ref_or_null"] = QueryScore.Green,
        ["index_merge"] = QueryScore.Green,
        ["unique_subquery"] = QueryScore.Green,
        ["index_subquery"] = QueryScore.Yellow,
        ["range"] = QueryScore.Green,
        ["index"] = QueryScore.Yellow,
        ["ALL"] = QueryScore.Red,
    };

    private static readonly Dictionary<string, string> AccessTypeExplanations = new(StringComparer.OrdinalIgnoreCase)
    {
        ["system"] = "The table has at most one row (system table). This is the fastest possible — MySQL treats it as a constant.",
        ["const"] = "MySQL found exactly one matching row using a PRIMARY KEY or UNIQUE index. Resolved once during optimization.",
        ["eq_ref"] = "For each row from the previous table, MySQL reads exactly one row using a UNIQUE index. This is the best join type.",
        ["ref"] = "MySQL uses a non-unique index to find matching rows. Good — MySQL seeks the B-tree and reads matching entries.",
        ["fulltext"] = "MySQL uses a FULLTEXT index for text search. Efficient for text queries.",
        ["ref_or_null"] = "Like 'ref' but also searches for NULL values. Generally efficient.",
        ["index_merge"] = "MySQL merges results from multiple indexes. Can be good, but sometimes indicates a missing composite index.",
        ["unique_subquery"] = "An index lookup in a subquery returning unique results. Efficient.",
        ["index_subquery"] = "An index lookup in a subquery. Acceptable but a JOIN rewrite may be faster.",
        ["range"] = "MySQL scans a range of the index (BETWEEN, <, >, IN). Efficient for bounded ranges.",
        ["index"] = "MySQL scans the entire index (not the table). Faster than ALL but still reads every index entry — not ideal for large tables.",
        ["ALL"] = "Full table scan — MySQL reads every row in the table. This is the worst access type. For joined tables this is catastrophic because it happens for EACH row of the driving table.",
    };

    public (QueryScore Score, List<QuerySuggestion> Suggestions) Evaluate(ProfiledQuery profiledQuery)
    {
        var suggestions = new List<QuerySuggestion>();
        var explain = profiledQuery.ExplainResult;

        if (explain is null)
            return (QueryScore.Green, suggestions);

        var worstScore = QueryScore.Green;

        foreach (var table in explain.NestedTables.Skip(1))
        {
            if (table.AccessType is null) continue;

            var score = AccessTypeScores.GetValueOrDefault(table.AccessType, QueryScore.Yellow);
            var explanation = AccessTypeExplanations.GetValueOrDefault(table.AccessType, "Unknown access type.");

            if (score == QueryScore.Red)
            {
                var multiplierWarning = "";
                var drivingTable = explain.NestedTables.FirstOrDefault();
                if (drivingTable?.RowsExamined > 0 && table.RowsExamined > 0)
                {
                    var totalReads = drivingTable.RowsExamined.Value * table.RowsExamined.Value;
                    multiplierWarning = $" With ~{drivingTable.RowsExamined:N0} rows from '{drivingTable.Table}', " +
                                        $"MySQL will read ~{table.RowsExamined:N0} rows from '{table.Table}' for EACH, " +
                                        $"resulting in ~{totalReads:N0} total row reads. ";
                }

                suggestions.Add(new QuerySuggestion
                {
                    Category = "Join Strategy",
                    Severity = QueryScore.Red,
                    Title = $"Full scan join on '{table.Table}' (access: {table.AccessType})",
                    Recommendation = $"Join to '{table.Table}' uses access type '{table.AccessType}'. {explanation}" +
                                     multiplierWarning +
                                     $"Fix: add an index on the join column in '{table.Table}'. " +
                                     "For example, if the JOIN is ON orders.user_id = users.id, " +
                                     "ensure users.id (or the equivalent column) has an index."
                });
            }
            else if (score == QueryScore.Yellow)
            {
                suggestions.Add(new QuerySuggestion
                {
                    Category = "Join Strategy",
                    Severity = QueryScore.Yellow,
                    Title = $"Suboptimal join on '{table.Table}' (access: {table.AccessType})",
                    Recommendation = $"Join to '{table.Table}' uses access type '{table.AccessType}'. {explanation} " +
                                     "Consider adding a more specific index on the join column to achieve 'eq_ref' or 'ref' access."
                });
            }
            else
            {
                suggestions.Add(new QuerySuggestion
                {
                    Category = "Join Strategy",
                    Severity = QueryScore.Green,
                    Title = $"Good join on '{table.Table}' (access: {table.AccessType})",
                    Recommendation = $"Join to '{table.Table}' uses access type '{table.AccessType}'. {explanation}"
                });
            }

            if (score > worstScore) worstScore = score;
        }

        return (worstScore, suggestions);
    }
}
