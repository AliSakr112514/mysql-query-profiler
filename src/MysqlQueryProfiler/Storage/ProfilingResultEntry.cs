using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Storage;

public class ProfilingResultEntry
{
    public required Guid Id { get; init; }
    public required DateTime Timestamp { get; init; }
    public required string HandlerName { get; init; }
    public required ProfilingReport Report { get; init; }
}
