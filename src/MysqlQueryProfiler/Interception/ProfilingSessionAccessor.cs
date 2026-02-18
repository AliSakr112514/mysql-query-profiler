using MysqlQueryProfiler.Configuration;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Interception;

public interface IProfilingSessionAccessor
{
    ProfilingSession? Current { get; }
    ProfilingSession StartNew();
    void Clear();
}

public class ProfilingSessionAccessor : IProfilingSessionAccessor
{
    private static readonly AsyncLocal<ProfilingSession?> _current = new();
    private readonly QueryProfilerOptions _options;

    public ProfilingSessionAccessor(IOptions<QueryProfilerOptions> options)
    {
        _options = options.Value;
    }

    public ProfilingSession? Current => _current.Value;

    public ProfilingSession StartNew()
    {
        var session = new ProfilingSession(_options.MaxCapturedQueriesPerSession);
        _current.Value = session;
        return session;
    }

    public void Clear()
    {
        _current.Value = null;
    }
}
