using System.Text.Json;

namespace MysqlQueryProfiler.Profiling;

public static class ExplainResultParser
{
    public static ExplainResult Parse(string json)
    {
        var root = new ExplainResult { RawJson = json };

        try
        {
            using var doc = JsonDocument.Parse(json);
            var rootElement = doc.RootElement;

            if (rootElement.TryGetProperty("query_block", out var queryBlock))
            {
                ParseQueryBlock(queryBlock, root);
            }
        }
        catch
        {
            // If parsing fails, return the raw result with no structured data
        }

        return root;
    }

    private static void ParseQueryBlock(JsonElement queryBlock, ExplainResult result)
    {
        if (queryBlock.TryGetProperty("cost_info", out var costInfo) &&
            costInfo.TryGetProperty("query_cost", out var queryCost))
        {
            if (double.TryParse(queryCost.GetString(), out var cost))
                result.QueryCost = cost;
        }

        if (queryBlock.TryGetProperty("ordering_operation", out var ordering))
        {
            result.UsesFilesort = true;
            if (ordering.TryGetProperty("nested_loop", out var nestedLoop))
            {
                ParseNestedLoop(nestedLoop, result);
            }
            if (ordering.TryGetProperty("table", out var orderingTable))
            {
                ParseTable(orderingTable, result);
            }
        }

        if (queryBlock.TryGetProperty("nested_loop", out var loop))
        {
            ParseNestedLoop(loop, result);
        }

        if (queryBlock.TryGetProperty("table", out var table))
        {
            ParseTable(table, result);
        }

        if (queryBlock.TryGetProperty("grouping_operation", out var grouping))
        {
            result.UsesTemporaryTable = true;
            if (grouping.TryGetProperty("nested_loop", out var groupLoop))
            {
                ParseNestedLoop(groupLoop, result);
            }
        }
    }

    private static void ParseNestedLoop(JsonElement nestedLoop, ExplainResult parent)
    {
        foreach (var item in nestedLoop.EnumerateArray())
        {
            if (item.TryGetProperty("table", out var table))
            {
                var nested = new ExplainResult { RawJson = table.GetRawText() };
                ParseTable(table, nested);
                parent.NestedTables.Add(nested);

                // Set parent fields from first table if not yet set
                if (parent.AccessType is null)
                {
                    parent.AccessType = nested.AccessType;
                    parent.Table = nested.Table;
                    parent.RowsExamined = nested.RowsExamined;
                    parent.RowsProduced = nested.RowsProduced;
                    parent.Filtered = nested.Filtered;
                    parent.PossibleKeys = nested.PossibleKeys;
                    parent.KeyUsed = nested.KeyUsed;
                    parent.KeyLength = nested.KeyLength;
                    parent.IsFullTableScan = nested.IsFullTableScan;
                }
            }
        }
    }

    private static void ParseTable(JsonElement table, ExplainResult result)
    {
        if (table.TryGetProperty("access_type", out var accessType))
            result.AccessType = accessType.GetString();

        if (table.TryGetProperty("table_name", out var tableName))
            result.Table = tableName.GetString();

        if (table.TryGetProperty("rows_examined_per_scan", out var rows))
            result.RowsExamined = rows.GetInt64();

        if (table.TryGetProperty("rows_produced_per_join", out var produced))
            result.RowsProduced = produced.GetInt64();

        if (table.TryGetProperty("filtered", out var filtered))
        {
            if (filtered.ValueKind == JsonValueKind.String)
            {
                if (double.TryParse(filtered.GetString(), out var f))
                    result.Filtered = f;
            }
            else
                result.Filtered = filtered.GetDouble();
        }

        if (table.TryGetProperty("possible_keys", out var possibleKeys))
        {
            var keys = new List<string>();
            foreach (var key in possibleKeys.EnumerateArray())
                if (key.GetString() is { } k) keys.Add(k);
            result.PossibleKeys = string.Join(", ", keys);
        }

        if (table.TryGetProperty("key", out var keyUsed))
            result.KeyUsed = keyUsed.GetString();

        if (table.TryGetProperty("key_length", out var keyLen))
        {
            if (keyLen.ValueKind == JsonValueKind.String && long.TryParse(keyLen.GetString(), out var kl))
                result.KeyLength = kl;
            else if (keyLen.ValueKind == JsonValueKind.Number)
                result.KeyLength = keyLen.GetInt64();
        }

        result.IsFullTableScan = result.AccessType is "ALL";

        // Parse per-table cost_info
        if (table.TryGetProperty("cost_info", out var tableCostInfo))
        {
            if (tableCostInfo.TryGetProperty("read_cost", out var readCost) &&
                double.TryParse(readCost.GetString(), out var rc))
                result.ReadCost = rc;

            if (tableCostInfo.TryGetProperty("eval_cost", out var evalCost) &&
                double.TryParse(evalCost.GetString(), out var ec))
                result.EvalCost = ec;

            if (tableCostInfo.TryGetProperty("data_read_per_join", out var dataRead))
                result.DataRead = dataRead.GetString();
        }

        // Parse EXPLAIN ANALYZE fields
        if (table.TryGetProperty("actual_rows", out var actualRows))
            result.ActualRows = actualRows.GetInt64();

        if (table.TryGetProperty("actual_time_first_row", out var timeFirst))
        {
            if (timeFirst.ValueKind == JsonValueKind.String)
            {
                if (double.TryParse(timeFirst.GetString(), out var tf))
                    result.ActualTimeFirstRow = tf;
            }
            else if (timeFirst.ValueKind == JsonValueKind.Number)
                result.ActualTimeFirstRow = timeFirst.GetDouble();
        }

        if (table.TryGetProperty("actual_time_last_row", out var timeLast))
        {
            if (timeLast.ValueKind == JsonValueKind.String)
            {
                if (double.TryParse(timeLast.GetString(), out var tl))
                    result.ActualTimeLastRow = tl;
            }
            else if (timeLast.ValueKind == JsonValueKind.Number)
                result.ActualTimeLastRow = timeLast.GetDouble();
        }
    }
}
