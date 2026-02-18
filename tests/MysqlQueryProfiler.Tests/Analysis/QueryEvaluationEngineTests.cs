using MysqlQueryProfiler.Analysis;
using MysqlQueryProfiler.Analysis.ScoringRules;
using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.Interception;
using MysqlQueryProfiler.Profiling;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Tests.Analysis;

public class QueryEvaluationEngineTests
{
    [Fact]
    public void Evaluate_UsesWorstScoreFromAllRules()
    {
        var options = Options.Create(new QueryProfilerOptions());
        var rules = new IScoringRule[]
        {
            new ExecutionTimeScoringRule(options),
            new IndexUsageScoringRule()
        };

        var engine = new QueryEvaluationEngine(rules);

        // Fast query but full table scan
        var query = new ProfiledQuery
        {
            CapturedQuery = new CapturedQuery { Sql = "SELECT * FROM users", NormalizedSql = "SELECT * FROM users" },
            Metrics = new QueryMetrics { ExecutionTime = TimeSpan.FromMilliseconds(10) },
            ExplainResult = new ExplainResult { AccessType = "ALL", Table = "users", IsFullTableScan = true }
        };

        engine.Evaluate(query);

        Assert.Equal(QueryScore.Red, query.OverallScore);
        Assert.NotEmpty(query.Suggestions);
    }

    [Fact]
    public void Evaluate_AllGreen_ReturnsGreen()
    {
        var options = Options.Create(new QueryProfilerOptions());
        var rules = new IScoringRule[]
        {
            new ExecutionTimeScoringRule(options),
            new IndexUsageScoringRule()
        };

        var engine = new QueryEvaluationEngine(rules);

        var query = new ProfiledQuery
        {
            CapturedQuery = new CapturedQuery { Sql = "SELECT 1", NormalizedSql = "SELECT ?" },
            Metrics = new QueryMetrics { ExecutionTime = TimeSpan.FromMilliseconds(5) },
            ExplainResult = new ExplainResult { AccessType = "const", Table = "dual" }
        };

        engine.Evaluate(query);

        Assert.Equal(QueryScore.Green, query.OverallScore);
    }

    [Fact]
    public void Evaluate_AggregatesSuggestions()
    {
        var options = Options.Create(new QueryProfilerOptions());
        var rules = new IScoringRule[]
        {
            new ExecutionTimeScoringRule(options),
            new IndexUsageScoringRule()
        };

        var engine = new QueryEvaluationEngine(rules);

        // Slow query with full table scan = suggestions from both rules
        var query = new ProfiledQuery
        {
            CapturedQuery = new CapturedQuery { Sql = "SELECT * FROM logs", NormalizedSql = "SELECT * FROM logs" },
            Metrics = new QueryMetrics { ExecutionTime = TimeSpan.FromMilliseconds(1000) },
            ExplainResult = new ExplainResult { AccessType = "ALL", Table = "logs", IsFullTableScan = true }
        };

        engine.Evaluate(query);

        Assert.True(query.Suggestions.Count >= 2);
    }
}
