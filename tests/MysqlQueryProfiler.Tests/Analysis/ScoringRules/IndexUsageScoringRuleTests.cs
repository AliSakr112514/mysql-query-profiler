using MysqlQueryProfiler.Analysis;
using MysqlQueryProfiler.Analysis.ScoringRules;
using MysqlQueryProfiler.Interception;
using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Tests.Analysis.ScoringRules;

public class IndexUsageScoringRuleTests
{
    private readonly IndexUsageScoringRule _rule = new();

    private static ProfiledQuery CreateQuery(ExplainResult? explain = null) => new()
    {
        CapturedQuery = new CapturedQuery { Sql = "SELECT 1", NormalizedSql = "SELECT ?" },
        Metrics = new QueryMetrics { ExecutionTime = TimeSpan.FromMilliseconds(10) },
        ExplainResult = explain
    };

    [Fact]
    public void Evaluate_NoExplain_ReturnsGreen()
    {
        var (score, suggestions) = _rule.Evaluate(CreateQuery());
        Assert.Equal(QueryScore.Green, score);
        Assert.Empty(suggestions);
    }

    [Fact]
    public void Evaluate_FullTableScan_ReturnsRed()
    {
        var explain = new ExplainResult { AccessType = "ALL", Table = "users", IsFullTableScan = true };
        var (score, suggestions) = _rule.Evaluate(CreateQuery(explain));
        Assert.Equal(QueryScore.Red, score);
        Assert.Contains(suggestions, s => s.Title.Contains("Full table scan"));
    }

    [Fact]
    public void Evaluate_Filesort_ReturnsYellow()
    {
        var explain = new ExplainResult { AccessType = "ref", Table = "users", KeyUsed = "idx_email", UsesFilesort = true };
        var (score, suggestions) = _rule.Evaluate(CreateQuery(explain));
        Assert.Equal(QueryScore.Yellow, score);
        Assert.Contains(suggestions, s => s.Title.Contains("filesort"));
    }

    [Fact]
    public void Evaluate_TemporaryTable_ReturnsYellow()
    {
        var explain = new ExplainResult { AccessType = "ref", Table = "users", KeyUsed = "idx_email", UsesTemporaryTable = true };
        var (score, suggestions) = _rule.Evaluate(CreateQuery(explain));
        Assert.Equal(QueryScore.Yellow, score);
        Assert.Contains(suggestions, s => s.Title.Contains("temporary table"));
    }

    [Fact]
    public void Evaluate_GoodIndex_ReturnsGreen()
    {
        var explain = new ExplainResult { AccessType = "ref", Table = "users", KeyUsed = "idx_email" };
        var (score, suggestions) = _rule.Evaluate(CreateQuery(explain));
        Assert.Equal(QueryScore.Green, score);
        Assert.Contains(suggestions, s => s.Severity == QueryScore.Green && s.Title.Contains("Good index lookup"));
    }
}
