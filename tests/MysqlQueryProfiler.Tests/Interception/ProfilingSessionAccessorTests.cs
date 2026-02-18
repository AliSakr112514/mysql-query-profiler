using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.Interception;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Tests.Interception;

public class ProfilingSessionAccessorTests
{
    private readonly ProfilingSessionAccessor _accessor;

    public ProfilingSessionAccessorTests()
    {
        var options = Options.Create(new QueryProfilerOptions());
        _accessor = new ProfilingSessionAccessor(options);
    }

    [Fact]
    public void Current_IsNullByDefault()
    {
        Assert.Null(_accessor.Current);
    }

    [Fact]
    public void StartNew_SetsCurrentSession()
    {
        var session = _accessor.StartNew();
        Assert.NotNull(_accessor.Current);
        Assert.Same(session, _accessor.Current);
    }

    [Fact]
    public void Clear_RemovesCurrentSession()
    {
        _accessor.StartNew();
        _accessor.Clear();
        Assert.Null(_accessor.Current);
    }

    [Fact]
    public void StartNew_ReplacesExistingSession()
    {
        var first = _accessor.StartNew();
        var second = _accessor.StartNew();
        Assert.Same(second, _accessor.Current);
        Assert.NotSame(first, second);
    }
}
