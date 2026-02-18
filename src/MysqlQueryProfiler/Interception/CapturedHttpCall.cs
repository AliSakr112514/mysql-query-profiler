namespace MysqlQueryProfiler.Interception;

public class CapturedHttpCall
{
    public string Url { get; set; } = string.Empty;
    public string Method { get; set; } = string.Empty;
    public int? StatusCode { get; set; }
    public TimeSpan Duration { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
}
