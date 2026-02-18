using System.Collections.Concurrent;
using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.Profiling;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Storage;

public class InMemoryProfilingResultStore : IProfilingResultStore
{
    private readonly ConcurrentDictionary<Guid, ProfilingResultEntry> _entries = new();
    private readonly ConcurrentQueue<Guid> _order = new();
    private readonly QueryProfilerOptions _options;

    public InMemoryProfilingResultStore(IOptions<QueryProfilerOptions> options)
    {
        _options = options.Value;
    }

    public void Store(ProfilingReport report)
    {
        var entry = new ProfilingResultEntry
        {
            Id = report.Id,
            Timestamp = report.Timestamp,
            HandlerName = report.HandlerInfo.HandlerTypeName,
            Report = report
        };

        _entries[report.Id] = entry;
        _order.Enqueue(report.Id);

        // LRU eviction
        while (_entries.Count > _options.MaxStoredResults && _order.TryDequeue(out var oldId))
        {
            _entries.TryRemove(oldId, out _);
        }
    }

    public ProfilingReport? GetById(Guid id)
    {
        return _entries.TryGetValue(id, out var entry) ? entry.Report : null;
    }

    public IReadOnlyList<ProfilingResultEntry> GetRecent(int count = 20)
    {
        return _entries.Values
            .OrderByDescending(e => e.Timestamp)
            .Take(count)
            .ToList();
    }

    public void Clear()
    {
        _entries.Clear();
        while (_order.TryDequeue(out _)) { }
    }
}
