using MysqlQueryProfiler.Analysis;
using MysqlQueryProfiler.Interception;
using MysqlQueryProfiler.MediatR;

namespace MysqlQueryProfiler.Profiling;

public class ProfilingReport
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
    public required HandlerInfo HandlerInfo { get; init; }
    public required HandlerExecutionResult ExecutionResult { get; init; }
    public List<ProfiledQuery> ProfiledQueries { get; init; } = new();
    public List<NplusOneGroup> NplusOneGroups { get; init; } = new();
    public List<CapturedHttpCall> CapturedHttpCalls { get; init; } = new();
    public int TotalQueries => ProfiledQueries.Count;
    public TimeSpan TotalDatabaseTime => TimeSpan.FromMilliseconds(
        ProfiledQueries.Sum(q => q.Metrics.ExecutionTime.TotalMilliseconds));
    public TimeSpan TotalExternalIoTime => TimeSpan.FromMilliseconds(
        CapturedHttpCalls.Sum(c => c.Duration.TotalMilliseconds));

    public MemoryMetrics? MemoryMetrics => ExecutionResult.MemoryMetrics;

    public QueryScore OverallScore
    {
        get
        {
            if (ProfiledQueries.Count == 0) return QueryScore.Green;
            return ProfiledQueries.Max(q => q.OverallScore);
        }
    }

    public int GreenCount => ProfiledQueries.Count(q => q.OverallScore == QueryScore.Green);
    public int YellowCount => ProfiledQueries.Count(q => q.OverallScore == QueryScore.Yellow);
    public int RedCount => ProfiledQueries.Count(q => q.OverallScore == QueryScore.Red);
}
