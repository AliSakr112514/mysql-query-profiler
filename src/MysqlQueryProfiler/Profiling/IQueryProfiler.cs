using MysqlQueryProfiler.MediatR;

namespace MysqlQueryProfiler.Profiling;

public interface IQueryProfiler
{
    Task<ProfilingReport> ProfileHandlerAsync(
        HandlerInfo handlerInfo,
        Dictionary<string, string>? requestParameters = null,
        CancellationToken cancellationToken = default);
}
