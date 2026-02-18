namespace MysqlQueryProfiler.Configuration;

public static class QueryProfilerDefaults
{
    public const string RoutePrefix = "/query-profiler";
    public const string DefaultUsername = "admin";
    public const string DefaultPassword = "admin";
    public const string CookieName = ".QueryProfiler.Auth";
    public const int CookieExpirationMinutes = 60;
    public const int MaxStoredResults = 100;
    public const int MaxCapturedQueriesPerSession = 500;

    // Scoring thresholds - Execution Time (milliseconds)
    public const double ExecutionTimeGreenThresholdMs = 100;
    public const double ExecutionTimeYellowThresholdMs = 500;

    // Scoring thresholds - Rows Scan Ratio (examined / returned)
    public const double RowsScanRatioGreenThreshold = 10;
    public const double RowsScanRatioYellowThreshold = 100;

    // Scoring thresholds - N+1 Detection
    public const int NplusOneMinOccurrences = 3;

    // Scoring thresholds - Rows Examined
    public const long RowsExaminedGreenThreshold = 1000;
    public const long RowsExaminedYellowThreshold = 10000;
}
