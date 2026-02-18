using MysqlQueryProfiler.Interception;
using MysqlQueryProfiler.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace MysqlQueryProfiler.DependencyInjection;

public static class ApplicationBuilderExtensions
{
    public static IApplicationBuilder UseQueryProfiler(this IApplicationBuilder app)
    {
        // Eagerly resolve HttpCallTracker to start DiagnosticListener subscription
        _ = app.ApplicationServices.GetRequiredService<HttpCallTracker>();

        app.UseMiddleware<QueryProfilerMiddleware>();
        return app;
    }
}
