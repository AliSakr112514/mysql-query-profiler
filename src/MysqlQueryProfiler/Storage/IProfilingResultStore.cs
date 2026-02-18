using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Storage;

public interface IProfilingResultStore
{
    void Store(ProfilingReport report);
    ProfilingReport? GetById(Guid id);
    IReadOnlyList<ProfilingResultEntry> GetRecent(int count = 20);
    void Clear();
}
