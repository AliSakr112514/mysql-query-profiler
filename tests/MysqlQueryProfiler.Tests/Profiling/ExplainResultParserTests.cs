using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Tests.Profiling;

public class ExplainResultParserTests
{
    [Fact]
    public void Parse_SimpleSelect_ExtractsFields()
    {
        var json = @"{
            ""query_block"": {
                ""cost_info"": {
                    ""query_cost"": ""1.00""
                },
                ""table"": {
                    ""table_name"": ""users"",
                    ""access_type"": ""const"",
                    ""key"": ""PRIMARY"",
                    ""rows_examined_per_scan"": 1,
                    ""rows_produced_per_join"": 1,
                    ""possible_keys"": [""PRIMARY""]
                }
            }
        }";

        var result = ExplainResultParser.Parse(json);

        Assert.Equal("users", result.Table);
        Assert.Equal("const", result.AccessType);
        Assert.Equal("PRIMARY", result.KeyUsed);
        Assert.Equal(1, result.RowsExamined);
        Assert.Equal(1.0, result.QueryCost);
        Assert.False(result.IsFullTableScan);
    }

    [Fact]
    public void Parse_FullTableScan_DetectsAccessTypeAll()
    {
        var json = @"{
            ""query_block"": {
                ""table"": {
                    ""table_name"": ""logs"",
                    ""access_type"": ""ALL"",
                    ""rows_examined_per_scan"": 50000,
                    ""rows_produced_per_join"": 50000
                }
            }
        }";

        var result = ExplainResultParser.Parse(json);

        Assert.True(result.IsFullTableScan);
        Assert.Equal("ALL", result.AccessType);
        Assert.Equal(50000, result.RowsExamined);
    }

    [Fact]
    public void Parse_NestedLoop_ExtractsJoinTables()
    {
        var json = @"{
            ""query_block"": {
                ""nested_loop"": [
                    {
                        ""table"": {
                            ""table_name"": ""orders"",
                            ""access_type"": ""ALL"",
                            ""rows_examined_per_scan"": 100,
                            ""rows_produced_per_join"": 100
                        }
                    },
                    {
                        ""table"": {
                            ""table_name"": ""items"",
                            ""access_type"": ""ref"",
                            ""key"": ""idx_order_id"",
                            ""rows_examined_per_scan"": 5,
                            ""rows_produced_per_join"": 500
                        }
                    }
                ]
            }
        }";

        var result = ExplainResultParser.Parse(json);

        Assert.Equal(2, result.NestedTables.Count);
        Assert.Equal("orders", result.NestedTables[0].Table);
        Assert.Equal("items", result.NestedTables[1].Table);
        Assert.Equal("ref", result.NestedTables[1].AccessType);
        Assert.Equal("idx_order_id", result.NestedTables[1].KeyUsed);
    }

    [Fact]
    public void Parse_OrderingOperation_DetectsFilesort()
    {
        var json = @"{
            ""query_block"": {
                ""ordering_operation"": {
                    ""table"": {
                        ""table_name"": ""users"",
                        ""access_type"": ""ALL"",
                        ""rows_examined_per_scan"": 1000,
                        ""rows_produced_per_join"": 1000
                    }
                }
            }
        }";

        var result = ExplainResultParser.Parse(json);
        Assert.True(result.UsesFilesort);
    }

    [Fact]
    public void Parse_InvalidJson_ReturnsEmptyResult()
    {
        var result = ExplainResultParser.Parse("not valid json");
        Assert.NotNull(result);
        Assert.Null(result.Table);
        Assert.Equal("not valid json", result.RawJson);
    }

    [Fact]
    public void Parse_EmptyQueryBlock_ReturnsEmptyResult()
    {
        var result = ExplainResultParser.Parse(@"{ ""query_block"": {} }");
        Assert.NotNull(result);
        Assert.Null(result.Table);
    }
}
