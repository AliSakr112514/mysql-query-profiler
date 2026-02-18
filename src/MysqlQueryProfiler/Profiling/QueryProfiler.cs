using System.Diagnostics;
using MediatR;
using MysqlQueryProfiler.Interception;
using MysqlQueryProfiler.MediatR;

namespace MysqlQueryProfiler.Profiling;

public class QueryProfiler : IQueryProfiler
{
    private readonly IMediator _mediator;
    private readonly IProfilingSessionAccessor _sessionAccessor;
    private readonly IHandlerDiscoveryService _handlerDiscovery;
    private readonly IPostExecutionAnalyzer _analyzer;

    public QueryProfiler(
        IMediator mediator,
        IProfilingSessionAccessor sessionAccessor,
        IHandlerDiscoveryService handlerDiscovery,
        IPostExecutionAnalyzer analyzer)
    {
        _mediator = mediator;
        _sessionAccessor = sessionAccessor;
        _handlerDiscovery = handlerDiscovery;
        _analyzer = analyzer;
    }

    public async Task<ProfilingReport> ProfileHandlerAsync(
        HandlerInfo handlerInfo,
        Dictionary<string, string>? requestParameters = null,
        CancellationToken cancellationToken = default)
    {
        // 1. Create request instance
        var request = _handlerDiscovery.CreateRequestInstance(handlerInfo.RequestType, requestParameters);

        // 2. Start profiling session
        var session = _sessionAccessor.StartNew();

        // 3. Execute handler via MediatR
        var stopwatch = Stopwatch.StartNew();
        HandlerExecutionResult executionResult;

        try
        {
            var sendMethod = typeof(IMediator).GetMethod(nameof(IMediator.Send))!
                .MakeGenericMethod(handlerInfo.ResponseType);

            var task = (Task)sendMethod.Invoke(_mediator, new[] { request, cancellationToken })!;
            await task;

            var resultProperty = task.GetType().GetProperty("Result");
            var response = resultProperty?.GetValue(task);

            stopwatch.Stop();
            executionResult = new HandlerExecutionResult
            {
                Success = true,
                Response = response,
                ExecutionTime = stopwatch.Elapsed,
                HandlerTypeName = handlerInfo.HandlerTypeName
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            executionResult = new HandlerExecutionResult
            {
                Success = false,
                ErrorMessage = ex.InnerException?.Message ?? ex.Message,
                ExecutionTime = stopwatch.Elapsed,
                HandlerTypeName = handlerInfo.HandlerTypeName
            };
        }
        finally
        {
            session.Complete();
            _sessionAccessor.Clear();
        }

        // 4. Delegate all post-execution analysis
        return await _analyzer.AnalyzeAsync(
            handlerInfo, executionResult, session.CapturedQueries, session.CapturedHttpCalls, cancellationToken);
    }
}
