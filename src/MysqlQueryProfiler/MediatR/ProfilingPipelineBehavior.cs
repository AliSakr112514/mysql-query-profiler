using System.Diagnostics;
using MediatR;
using MysqlQueryProfiler.Interception;
using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.MediatR;

public class ProfilingPipelineBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IProfilingArmingService _armingService;
    private readonly IProfilingSessionAccessor _sessionAccessor;
    private readonly IPostExecutionAnalyzer _analyzer;

    public ProfilingPipelineBehavior(
        IProfilingArmingService armingService,
        IProfilingSessionAccessor sessionAccessor,
        IPostExecutionAnalyzer analyzer)
    {
        _armingService = armingService;
        _sessionAccessor = sessionAccessor;
        _analyzer = analyzer;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        // Fast path: single dictionary lookup, null for 99.9% of requests
        var armingEntry = _armingService.TryClaim(typeof(TRequest));

        if (armingEntry is null)
        {
            return await next();
        }

        // Armed: start profiling session and capture queries
        var session = _sessionAccessor.StartNew();
        var stopwatch = Stopwatch.StartNew();

        // Memory tracking
        var memBefore = GC.GetAllocatedBytesForCurrentThread();
        var gen0Before = GC.CollectionCount(0);
        var gen1Before = GC.CollectionCount(1);
        var gen2Before = GC.CollectionCount(2);

        HandlerExecutionResult executionResult;
        TResponse response;

        try
        {
            response = await next();
            stopwatch.Stop();

            var memoryMetrics = CaptureMemoryMetrics(memBefore, gen0Before, gen1Before, gen2Before);

            executionResult = new HandlerExecutionResult
            {
                Success = true,
                Response = response,
                ExecutionTime = stopwatch.Elapsed,
                HandlerTypeName = armingEntry.HandlerInfo.HandlerTypeName,
                MemoryMetrics = memoryMetrics
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();

            var memoryMetrics = CaptureMemoryMetrics(memBefore, gen0Before, gen1Before, gen2Before);

            executionResult = new HandlerExecutionResult
            {
                Success = false,
                ErrorMessage = ex.InnerException?.Message ?? ex.Message,
                ExecutionTime = stopwatch.Elapsed,
                HandlerTypeName = armingEntry.HandlerInfo.HandlerTypeName,
                MemoryMetrics = memoryMetrics
            };

            // Complete session before analysis so EXPLAIN queries aren't captured
            session.Complete();
            _sessionAccessor.Clear();

            try
            {
                var report = await _analyzer.AnalyzeAsync(
                    armingEntry.HandlerInfo,
                    executionResult,
                    session.CapturedQueries,
                    session.CapturedHttpCalls,
                    cancellationToken);
                _armingService.Complete(armingEntry.Id, report.Id);
            }
            catch (Exception analysisEx)
            {
                _armingService.Fail(armingEntry.Id, $"Analysis failed: {analysisEx.Message}");
            }

            throw; // Re-throw so the real request is unaffected
        }

        // Happy path: handler succeeded
        session.Complete();
        _sessionAccessor.Clear();

        try
        {
            var report = await _analyzer.AnalyzeAsync(
                armingEntry.HandlerInfo,
                executionResult,
                session.CapturedQueries,
                session.CapturedHttpCalls,
                cancellationToken);
            _armingService.Complete(armingEntry.Id, report.Id);
        }
        catch (Exception analysisEx)
        {
            _armingService.Fail(armingEntry.Id, $"Analysis failed: {analysisEx.Message}");
        }

        return response;
    }

    private static MemoryMetrics CaptureMemoryMetrics(
        long memBefore, int gen0Before, int gen1Before, int gen2Before)
    {
        return new MemoryMetrics
        {
            AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - memBefore,
            Gen0Collections = GC.CollectionCount(0) - gen0Before,
            Gen1Collections = GC.CollectionCount(1) - gen1Before,
            Gen2Collections = GC.CollectionCount(2) - gen2Before
        };
    }
}
