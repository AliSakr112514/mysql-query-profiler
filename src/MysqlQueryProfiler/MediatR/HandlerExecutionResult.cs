using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.MediatR;

public class HandlerExecutionResult
{
    public bool Success { get; init; }
    public object? Response { get; init; }
    public string? ErrorMessage { get; init; }
    public TimeSpan ExecutionTime { get; init; }
    public string HandlerTypeName { get; init; } = string.Empty;
    public MemoryMetrics? MemoryMetrics { get; set; }
}
