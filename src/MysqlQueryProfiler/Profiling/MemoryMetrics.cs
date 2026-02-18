namespace MysqlQueryProfiler.Profiling;

public class MemoryMetrics
{
    public long AllocatedBytes { get; init; }
    public int Gen0Collections { get; init; }
    public int Gen1Collections { get; init; }
    public int Gen2Collections { get; init; }

    public string FormattedAllocated => AllocatedBytes switch
    {
        < 1024 => $"{AllocatedBytes} B",
        < 1024 * 1024 => $"{AllocatedBytes / 1024.0:F1} KB",
        < 1024 * 1024 * 1024 => $"{AllocatedBytes / (1024.0 * 1024):F1} MB",
        _ => $"{AllocatedBytes / (1024.0 * 1024 * 1024):F2} GB"
    };
}
