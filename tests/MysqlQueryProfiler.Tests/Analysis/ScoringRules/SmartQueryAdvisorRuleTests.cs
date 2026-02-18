using MysqlQueryProfiler.Analysis;
using MysqlQueryProfiler.Analysis.ScoringRules;
using MysqlQueryProfiler.Interception;
using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Tests.Analysis.ScoringRules;

public class SmartQueryAdvisorRuleTests
{
    private readonly SmartQueryAdvisorRule _rule = new();

    private static ProfiledQuery CreateQuery(string sql, ExplainResult? explain = null) => new()
    {
        CapturedQuery = new CapturedQuery { Sql = sql, NormalizedSql = sql },
        Metrics = new QueryMetrics { ExecutionTime = TimeSpan.FromMilliseconds(10) },
        ExplainResult = explain
    };

    // === SELECT * Detection ===

    [Fact]
    public void Evaluate_SelectStar_ReturnsSuggestion()
    {
        var (_, suggestions) = _rule.Evaluate(CreateQuery("SELECT * FROM users WHERE id = 1"));
        Assert.Contains(suggestions, s => s.Title.Contains("SELECT *"));
    }

    [Fact]
    public void Evaluate_SelectStar_WithFullScan_ReturnsRed()
    {
        var q = CreateQuery("SELECT * FROM users",
            new ExplainResult { IsFullTableScan = true, Table = "users", AccessType = "ALL" });
        var (score, suggestions) = _rule.Evaluate(q);
        Assert.Equal(QueryScore.Red, score);
        Assert.Contains(suggestions, s => s.Title.Contains("SELECT *") && s.Severity == QueryScore.Red);
    }

    [Fact]
    public void Evaluate_SelectSpecificColumns_NoSelectStarSuggestion()
    {
        var (_, suggestions) = _rule.Evaluate(CreateQuery("SELECT id, name FROM users WHERE id = 1"));
        Assert.DoesNotContain(suggestions, s => s.Title.Contains("SELECT *"));
    }

    // === Function on Column ===

    [Fact]
    public void Evaluate_YearFunction_ReturnsSuggestion()
    {
        var (_, suggestions) = _rule.Evaluate(CreateQuery("SELECT * FROM orders WHERE YEAR(created_at) = 2024"));
        Assert.Contains(suggestions, s => s.Title.Contains("YEAR()"));
    }

    [Fact]
    public void Evaluate_UpperFunction_ReturnsSuggestion()
    {
        var (_, suggestions) = _rule.Evaluate(CreateQuery("SELECT * FROM users WHERE UPPER(name) = 'JOHN'"));
        Assert.Contains(suggestions, s => s.Title.Contains("UPPER()"));
    }

    // === Leading Wildcard LIKE ===

    [Fact]
    public void Evaluate_LeadingWildcard_ReturnsSuggestion()
    {
        var (_, suggestions) = _rule.Evaluate(CreateQuery("SELECT * FROM products WHERE name LIKE '%phone'"));
        Assert.Contains(suggestions, s => s.Title.Contains("Leading wildcard"));
    }

    [Fact]
    public void Evaluate_TrailingWildcard_NoLeadingWildcardSuggestion()
    {
        var (_, suggestions) = _rule.Evaluate(CreateQuery("SELECT * FROM products WHERE name LIKE 'phone%'"));
        Assert.DoesNotContain(suggestions, s => s.Title.Contains("Leading wildcard"));
    }

    // === OR Condition ===

    [Fact]
    public void Evaluate_OrDifferentColumns_ReturnsSuggestion()
    {
        var q = CreateQuery("SELECT * FROM users WHERE email = 'x' OR phone = 'y'",
            new ExplainResult { IsFullTableScan = true, Table = "users", AccessType = "ALL" });
        var (_, suggestions) = _rule.Evaluate(q);
        Assert.Contains(suggestions, s => s.Title.Contains("OR condition"));
    }

    [Fact]
    public void Evaluate_OrSameColumn_NoOrSuggestion()
    {
        var (_, suggestions) = _rule.Evaluate(CreateQuery("SELECT * FROM users WHERE status = 'a' OR status = 'b'"));
        Assert.DoesNotContain(suggestions, s => s.Title.Contains("OR condition"));
    }

    // === Subquery IN ===

    [Fact]
    public void Evaluate_SubqueryIn_ReturnsSuggestion()
    {
        var (_, suggestions) = _rule.Evaluate(
            CreateQuery("SELECT * FROM orders WHERE user_id IN (SELECT id FROM users WHERE active = 1)"));
        Assert.Contains(suggestions, s => s.Title.Contains("Subquery"));
    }

    // === Large IN List ===

    [Fact]
    public void Evaluate_LargeInList_ReturnsSuggestion()
    {
        var values = string.Join(",", Enumerable.Range(1, 50));
        var (_, suggestions) = _rule.Evaluate(CreateQuery($"SELECT * FROM users WHERE id IN ({values})"));
        Assert.Contains(suggestions, s => s.Title.Contains("Large IN list"));
    }

    // === ORDER BY + LIMIT with filesort ===

    [Fact]
    public void Evaluate_OrderByLimitWithFilesort_ReturnsSuggestion()
    {
        var q = CreateQuery("SELECT * FROM orders ORDER BY created_at DESC LIMIT 10",
            new ExplainResult { UsesFilesort = true, Table = "orders", AccessType = "ALL" });
        var (_, suggestions) = _rule.Evaluate(q);
        Assert.Contains(suggestions, s => s.Title.Contains("ORDER BY"));
    }

    // === Clean Query ===

    [Fact]
    public void Evaluate_CleanQuery_NoSmartSuggestions()
    {
        var q = CreateQuery("SELECT id, name FROM users WHERE id = ?",
            new ExplainResult { AccessType = "const", Table = "users", KeyUsed = "PRIMARY" });
        var (score, suggestions) = _rule.Evaluate(q);
        Assert.Equal(QueryScore.Green, score);
        Assert.Empty(suggestions);
    }
}
