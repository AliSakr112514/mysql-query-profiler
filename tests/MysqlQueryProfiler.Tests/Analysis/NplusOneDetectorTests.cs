using MysqlQueryProfiler.Analysis;
using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.Interception;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Tests.Analysis;

public class NplusOneDetectorTests
{
    private readonly NplusOneDetector _detector;

    public NplusOneDetectorTests()
    {
        var options = Options.Create(new QueryProfilerOptions { NplusOneMinOccurrences = 3 });
        _detector = new NplusOneDetector(options);
    }

    [Fact]
    public void Detect_NoRepeatedQueries_ReturnsEmpty()
    {
        var queries = new List<CapturedQuery>
        {
            new() { Sql = "SELECT * FROM users WHERE id = 1", NormalizedSql = "SELECT * FROM users WHERE id = ?" },
            new() { Sql = "SELECT * FROM orders WHERE id = 2", NormalizedSql = "SELECT * FROM orders WHERE id = ?" }
        };

        var result = _detector.Detect(queries);
        Assert.Empty(result);
    }

    [Fact]
    public void Detect_RepeatedQueries_DetectsPattern()
    {
        var queries = new List<CapturedQuery>
        {
            new() { Sql = "SELECT * FROM users WHERE id = 1", NormalizedSql = "SELECT * FROM users WHERE id = ?" },
            new() { Sql = "SELECT * FROM users WHERE id = 2", NormalizedSql = "SELECT * FROM users WHERE id = ?" },
            new() { Sql = "SELECT * FROM users WHERE id = 3", NormalizedSql = "SELECT * FROM users WHERE id = ?" },
        };

        var result = _detector.Detect(queries);

        Assert.Single(result);
        Assert.Equal(3, result[0].Occurrences);
        Assert.Equal("SELECT * FROM users WHERE id = ?", result[0].NormalizedSql);
    }

    [Fact]
    public void Detect_BelowThreshold_ReturnsEmpty()
    {
        var queries = new List<CapturedQuery>
        {
            new() { Sql = "SELECT * FROM users WHERE id = 1", NormalizedSql = "SELECT * FROM users WHERE id = ?" },
            new() { Sql = "SELECT * FROM users WHERE id = 2", NormalizedSql = "SELECT * FROM users WHERE id = ?" },
        };

        var result = _detector.Detect(queries);
        Assert.Empty(result);
    }

    [Fact]
    public void Detect_IgnoresNonSelectQueries()
    {
        var queries = new List<CapturedQuery>
        {
            new() { Sql = "UPDATE users SET name = 'a' WHERE id = 1", NormalizedSql = "UPDATE users SET name = '?' WHERE id = ?" },
            new() { Sql = "UPDATE users SET name = 'b' WHERE id = 2", NormalizedSql = "UPDATE users SET name = '?' WHERE id = ?" },
            new() { Sql = "UPDATE users SET name = 'c' WHERE id = 3", NormalizedSql = "UPDATE users SET name = '?' WHERE id = ?" },
        };

        var result = _detector.Detect(queries);
        Assert.Empty(result);
    }

    [Fact]
    public void Detect_MultipleGroups_ReturnsAllOrderedByCount()
    {
        var queries = new List<CapturedQuery>
        {
            new() { Sql = "SELECT * FROM users WHERE id = 1", NormalizedSql = "SELECT * FROM users WHERE id = ?" },
            new() { Sql = "SELECT * FROM users WHERE id = 2", NormalizedSql = "SELECT * FROM users WHERE id = ?" },
            new() { Sql = "SELECT * FROM users WHERE id = 3", NormalizedSql = "SELECT * FROM users WHERE id = ?" },
            new() { Sql = "SELECT * FROM orders WHERE user_id = 1", NormalizedSql = "SELECT * FROM orders WHERE user_id = ?" },
            new() { Sql = "SELECT * FROM orders WHERE user_id = 2", NormalizedSql = "SELECT * FROM orders WHERE user_id = ?" },
            new() { Sql = "SELECT * FROM orders WHERE user_id = 3", NormalizedSql = "SELECT * FROM orders WHERE user_id = ?" },
            new() { Sql = "SELECT * FROM orders WHERE user_id = 4", NormalizedSql = "SELECT * FROM orders WHERE user_id = ?" },
        };

        var result = _detector.Detect(queries);

        Assert.Equal(2, result.Count);
        Assert.Equal(4, result[0].Occurrences); // orders first (more occurrences)
        Assert.Equal(3, result[1].Occurrences);
    }
}
