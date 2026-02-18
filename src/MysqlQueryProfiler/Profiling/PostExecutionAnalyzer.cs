using MysqlQueryProfiler.Analysis;
using MysqlQueryProfiler.Interception;
using MysqlQueryProfiler.MediatR;
using MysqlQueryProfiler.Storage;

namespace MysqlQueryProfiler.Profiling;

public interface IPostExecutionAnalyzer
{
    Task<ProfilingReport> AnalyzeAsync(
        HandlerInfo handlerInfo,
        HandlerExecutionResult executionResult,
        IReadOnlyCollection<CapturedQuery> capturedQueries,
        IReadOnlyCollection<CapturedHttpCall> capturedHttpCalls,
        CancellationToken cancellationToken = default);
}

public class PostExecutionAnalyzer : IPostExecutionAnalyzer
{
    private readonly ExplainAnalyzer _explainAnalyzer;
    private readonly IQueryEvaluationEngine _evaluationEngine;
    private readonly NplusOneDetector _nplusOneDetector;
    private readonly IProfilingResultStore _resultStore;

    public PostExecutionAnalyzer(
        ExplainAnalyzer explainAnalyzer,
        IQueryEvaluationEngine evaluationEngine,
        NplusOneDetector nplusOneDetector,
        IProfilingResultStore resultStore)
    {
        _explainAnalyzer = explainAnalyzer;
        _evaluationEngine = evaluationEngine;
        _nplusOneDetector = nplusOneDetector;
        _resultStore = resultStore;
    }

    public async Task<ProfilingReport> AnalyzeAsync(
        HandlerInfo handlerInfo,
        HandlerExecutionResult executionResult,
        IReadOnlyCollection<CapturedQuery> capturedQueries,
        IReadOnlyCollection<CapturedHttpCall> capturedHttpCalls,
        CancellationToken cancellationToken = default)
    {
        var profiledQueries = new List<ProfiledQuery>();

        foreach (var captured in capturedQueries)
        {
            var profiled = new ProfiledQuery
            {
                CapturedQuery = captured,
                Metrics = new QueryMetrics
                {
                    ExecutionTime = captured.Duration,
                    RowsReturned = captured.RowsReturned
                }
            };

            var explainResult = await _explainAnalyzer.AnalyzeAsync(captured, cancellationToken);
            profiled.ExplainResult = explainResult;

            if (explainResult is not null)
            {
                profiled.Metrics.RowsExamined = explainResult.RowsExamined;
            }

            profiledQueries.Add(profiled);
        }

        var nplusOneGroups = _nplusOneDetector.Detect(capturedQueries);

        foreach (var group in nplusOneGroups)
        {
            foreach (var profiled in profiledQueries)
            {
                if (profiled.CapturedQuery.NormalizedSql == group.NormalizedSql)
                {
                    profiled.NplusOneGroup = group;
                }
            }
        }

        foreach (var profiled in profiledQueries)
        {
            _evaluationEngine.Evaluate(profiled);
        }

        var report = new ProfilingReport
        {
            HandlerInfo = handlerInfo,
            ExecutionResult = executionResult,
            ProfiledQueries = profiledQueries,
            NplusOneGroups = nplusOneGroups,
            CapturedHttpCalls = capturedHttpCalls.ToList()
        };

        _resultStore.Store(report);

        return report;
    }
}
