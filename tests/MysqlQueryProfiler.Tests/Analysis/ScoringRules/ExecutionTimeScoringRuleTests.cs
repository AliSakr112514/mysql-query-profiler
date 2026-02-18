using MysqlQueryProfiler.Analysis;
using MysqlQueryProfiler.Analysis.ScoringRules;
using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.Interception;
using MysqlQueryProfiler.Profiling;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Tests.Analysis.ScoringRules;

public class ExecutionTimeScoringRuleTests
{
    private readonly ExecutionTimeScoringRule _rule;

    public ExecutionTimeScoringRuleTests()
    {
        var options = Options.Create(new QueryProfilerOptions());
        _rule = new ExecutionTimeScoringRule(options);
    }

    private static ProfiledQuery CreateQuery(double ms) => new()
    {
        CapturedQuery = new CapturedQuery { Sql = "SELECT 1", NormalizedSql = "SELECT ?" },
        Metrics = new QueryMetrics { ExecutionTime = TimeSpan.FromMilliseconds(ms) }
    };

    [Fact]
    public void Evaluate_FastQuery_ReturnsGreen()
    {
        var (score, suggestions) = _rule.Evaluate(CreateQuery(50));
        Assert.Equal(QueryScore.Green, score);
        Assert.Single(suggestions);
        Assert.Equal(QueryScore.Green, suggestions[0].Severity);
    }

    [Fact]
    public void Evaluate_ModerateQuery_ReturnsYellow()
    {
        var (score, suggestions) = _rule.Evaluate(CreateQuery(200));
        Assert.Equal(QueryScore.Yellow, score);
        Assert.Single(suggestions);
        Assert.Equal("Performance", suggestions[0].Category);
    }

    [Fact]
    public void Evaluate_SlowQuery_ReturnsRed()
    {
        var (score, suggestions) = _rule.Evaluate(CreateQuery(1000));
        Assert.Equal(QueryScore.Red, score);
        Assert.Single(suggestions);
    }

    [Fact]
    public void Evaluate_AtGreenThreshold_ReturnsGreen()
    {
        var (score, _) = _rule.Evaluate(CreateQuery(100));
        Assert.Equal(QueryScore.Green, score);
    }
}
