namespace MysqlQueryProfiler.Configuration;

public class QueryProfilerOptions
{
    public string RoutePrefix { get; set; } = QueryProfilerDefaults.RoutePrefix;
    public string Username { get; set; } = QueryProfilerDefaults.DefaultUsername;
    public string Password { get; set; } = QueryProfilerDefaults.DefaultPassword;
    public int CookieExpirationMinutes { get; set; } = QueryProfilerDefaults.CookieExpirationMinutes;
    public int MaxStoredResults { get; set; } = QueryProfilerDefaults.MaxStoredResults;
    public int MaxCapturedQueriesPerSession { get; set; } = QueryProfilerDefaults.MaxCapturedQueriesPerSession;
    public bool EnableExplainAnalyze { get; set; } = false;

    // Scoring thresholds
    public double ExecutionTimeGreenThresholdMs { get; set; } = QueryProfilerDefaults.ExecutionTimeGreenThresholdMs;
    public double ExecutionTimeYellowThresholdMs { get; set; } = QueryProfilerDefaults.ExecutionTimeYellowThresholdMs;
    public double RowsScanRatioGreenThreshold { get; set; } = QueryProfilerDefaults.RowsScanRatioGreenThreshold;
    public double RowsScanRatioYellowThreshold { get; set; } = QueryProfilerDefaults.RowsScanRatioYellowThreshold;
    public int NplusOneMinOccurrences { get; set; } = QueryProfilerDefaults.NplusOneMinOccurrences;
    public long RowsExaminedGreenThreshold { get; set; } = QueryProfilerDefaults.RowsExaminedGreenThreshold;
    public long RowsExaminedYellowThreshold { get; set; } = QueryProfilerDefaults.RowsExaminedYellowThreshold;

    /// <summary>
    /// Assemblies to scan for MediatR handler discovery. If empty, all loaded assemblies are scanned.
    /// </summary>
    public List<System.Reflection.Assembly> AssembliesToScan { get; set; } = new();
}
