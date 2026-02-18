using MysqlQueryProfiler.Interception;

namespace MysqlQueryProfiler.Tests.Interception;

public class ProfilingSessionTests
{
    [Fact]
    public void NewSession_IsActive()
    {
        var session = new ProfilingSession(100);
        Assert.True(session.IsActive);
        Assert.Null(session.CompletedAt);
    }

    [Fact]
    public void Complete_MarksSessionInactive()
    {
        var session = new ProfilingSession(100);
        session.Complete();
        Assert.False(session.IsActive);
        Assert.NotNull(session.CompletedAt);
    }

    [Fact]
    public void AddQuery_CapturesQuery()
    {
        var session = new ProfilingSession(100);
        var query = new CapturedQuery { Sql = "SELECT 1", NormalizedSql = "SELECT ?" };

        session.AddQuery(query);

        Assert.Single(session.CapturedQueries);
        Assert.Equal("SELECT 1", session.CapturedQueries.First().Sql);
    }

    [Fact]
    public void AddQuery_RespectsMaxLimit()
    {
        var session = new ProfilingSession(2);

        session.AddQuery(new CapturedQuery { Sql = "SELECT 1", NormalizedSql = "SELECT ?" });
        session.AddQuery(new CapturedQuery { Sql = "SELECT 2", NormalizedSql = "SELECT ?" });
        session.AddQuery(new CapturedQuery { Sql = "SELECT 3", NormalizedSql = "SELECT ?" });

        Assert.Equal(2, session.CapturedQueries.Count);
    }

    [Fact]
    public void AddQuery_IgnoredAfterComplete()
    {
        var session = new ProfilingSession(100);
        session.AddQuery(new CapturedQuery { Sql = "SELECT 1", NormalizedSql = "SELECT ?" });
        session.Complete();
        session.AddQuery(new CapturedQuery { Sql = "SELECT 2", NormalizedSql = "SELECT ?" });

        Assert.Single(session.CapturedQueries);
    }

    [Fact]
    public void SessionId_IsUnique()
    {
        var s1 = new ProfilingSession(100);
        var s2 = new ProfilingSession(100);
        Assert.NotEqual(s1.SessionId, s2.SessionId);
    }
}
