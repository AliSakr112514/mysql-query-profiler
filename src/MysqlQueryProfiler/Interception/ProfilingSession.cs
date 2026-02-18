using System.Collections.Concurrent;

namespace MysqlQueryProfiler.Interception;

public class ProfilingSession
{
    private readonly ConcurrentBag<CapturedQuery> _queries = new();
    private readonly ConcurrentBag<CapturedHttpCall> _httpCalls = new();
    private readonly int _maxQueries;

    public ProfilingSession(int maxQueries)
    {
        _maxQueries = maxQueries;
    }

    public Guid SessionId { get; } = Guid.NewGuid();
    public DateTime StartedAt { get; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; private set; }
    public bool IsActive => CompletedAt is null;
    public IReadOnlyCollection<CapturedQuery> CapturedQueries => _queries.ToArray();
    public IReadOnlyCollection<CapturedHttpCall> CapturedHttpCalls => _httpCalls.ToArray();

    public void AddQuery(CapturedQuery query)
    {
        if (!IsActive) return;
        if (_queries.Count >= _maxQueries) return;
        _queries.Add(query);
    }

    public void AddHttpCall(CapturedHttpCall httpCall)
    {
        if (!IsActive) return;
        _httpCalls.Add(httpCall);
    }

    public void Complete()
    {
        CompletedAt = DateTime.UtcNow;
    }
}
