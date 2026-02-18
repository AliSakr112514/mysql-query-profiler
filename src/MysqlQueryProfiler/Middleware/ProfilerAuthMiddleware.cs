using MysqlQueryProfiler.Authentication;
using MysqlQueryProfiler.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Middleware;

public class ProfilerAuthMiddleware
{
    private readonly RequestDelegate _next;
    private readonly QueryProfilerOptions _options;

    public ProfilerAuthMiddleware(RequestDelegate next, IOptions<QueryProfilerOptions> options)
    {
        _next = next;
        _options = options.Value;
    }

    public async Task InvokeAsync(HttpContext context, ProfilerCookieManager cookieManager)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var prefix = _options.RoutePrefix.TrimEnd('/');

        // Only apply to profiler routes
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        var relativePath = path[prefix.Length..].TrimStart('/').ToLowerInvariant();

        // Allow login page and login POST
        if (relativePath is "" or "login")
        {
            await _next(context);
            return;
        }

        // Check authentication
        if (!cookieManager.IsAuthenticated(context.Request))
        {
            context.Response.Redirect($"{prefix}/login");
            return;
        }

        await _next(context);
    }
}
