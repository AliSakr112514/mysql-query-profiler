using System.Text.Json;
using MysqlQueryProfiler.Authentication;
using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.MediatR;
using MysqlQueryProfiler.Profiling;
using MysqlQueryProfiler.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Middleware;

public class QueryProfilerMiddleware
{
    private readonly RequestDelegate _next;
    private readonly QueryProfilerOptions _options;

    public QueryProfilerMiddleware(RequestDelegate next, IOptions<QueryProfilerOptions> options)
    {
        _next = next;
        _options = options.Value;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var prefix = _options.RoutePrefix.TrimEnd('/');

        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        var relativePath = path[prefix.Length..].TrimStart('/').ToLowerInvariant();
        var cookieManager = context.RequestServices.GetRequiredService<ProfilerCookieManager>();

        // Handle API routes
        if (relativePath.StartsWith("api/"))
        {
            if (!cookieManager.IsAuthenticated(context.Request))
            {
                context.Response.StatusCode = 401;
                return;
            }

            await HandleApiRoute(context, relativePath, prefix);
            return;
        }

        // Handle page routes
        switch (relativePath)
        {
            case "" or "login":
                await HandleLogin(context, cookieManager, prefix);
                break;
            case "logout":
                cookieManager.ClearAuthCookie(context.Response);
                context.Response.Redirect($"{prefix}/login");
                break;
            case "dashboard":
                if (!cookieManager.IsAuthenticated(context.Request))
                {
                    context.Response.Redirect($"{prefix}/login");
                    return;
                }
                await HandleDashboard(context, prefix);
                break;
            case var p when p.StartsWith("profile"):
                if (!cookieManager.IsAuthenticated(context.Request))
                {
                    context.Response.Redirect($"{prefix}/login");
                    return;
                }
                await HandleProfile(context, prefix);
                break;
            case var p when p.StartsWith("result/"):
                if (!cookieManager.IsAuthenticated(context.Request))
                {
                    context.Response.Redirect($"{prefix}/login");
                    return;
                }
                await HandleResultDetail(context, prefix, p);
                break;
            case var p when p.StartsWith("query/"):
                if (!cookieManager.IsAuthenticated(context.Request))
                {
                    context.Response.Redirect($"{prefix}/login");
                    return;
                }
                await HandleQueryDetail(context, prefix, p);
                break;
            default:
                await _next(context);
                break;
        }
    }

    private async Task HandleApiRoute(HttpContext context, string relativePath, string prefix)
    {
        var jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        switch (relativePath)
        {
            case "api/handlers":
            {
                var discovery = context.RequestServices.GetRequiredService<IHandlerDiscoveryService>();
                var handlers = discovery.DiscoverHandlers();
                var result = handlers.Select(h => new
                {
                    h.HandlerTypeName,
                    h.HandlerFullTypeName,
                    h.RequestTypeName,
                    h.ResponseTypeName,
                    RequestProperties = h.RequestProperties.Select(p => new
                    {
                        p.Name,
                        p.TypeName,
                        p.IsNullable
                    })
                });
                context.Response.ContentType = "application/json";
                await JsonSerializer.SerializeAsync(context.Response.Body, result, jsonOptions);
                break;
            }
            case "api/profile":
            {
                if (context.Request.Method != "POST")
                {
                    context.Response.StatusCode = 405;
                    return;
                }

                var body = await JsonSerializer.DeserializeAsync<ProfileRequest>(
                    context.Request.Body, jsonOptions);

                if (body is null)
                {
                    context.Response.StatusCode = 400;
                    return;
                }

                var discovery = context.RequestServices.GetRequiredService<IHandlerDiscoveryService>();
                var handlers = discovery.DiscoverHandlers();
                var handler = handlers.FirstOrDefault(h =>
                    h.HandlerFullTypeName == body.HandlerFullTypeName);

                if (handler is null)
                {
                    context.Response.StatusCode = 404;
                    await context.Response.WriteAsync("Handler not found");
                    return;
                }

                var profiler = context.RequestServices.GetRequiredService<IQueryProfiler>();
                var report = await profiler.ProfileHandlerAsync(handler, body.Parameters);

                context.Response.ContentType = "application/json";
                await JsonSerializer.SerializeAsync(context.Response.Body, new
                {
                    report.Id,
                    report.Timestamp,
                    HandlerName = report.HandlerInfo.HandlerTypeName,
                    report.TotalQueries,
                    TotalDatabaseTimeMs = report.TotalDatabaseTime.TotalMilliseconds,
                    ExecutionTimeMs = report.ExecutionResult.ExecutionTime.TotalMilliseconds,
                    report.ExecutionResult.Success,
                    report.ExecutionResult.ErrorMessage,
                    OverallScore = report.OverallScore.ToString(),
                    report.GreenCount,
                    report.YellowCount,
                    report.RedCount,
                    NplusOneCount = report.NplusOneGroups.Count
                }, jsonOptions);
                break;
            }
            case "api/results":
            {
                var store = context.RequestServices.GetRequiredService<IProfilingResultStore>();
                var results = store.GetRecent();
                context.Response.ContentType = "application/json";
                await JsonSerializer.SerializeAsync(context.Response.Body, results.Select(r => new
                {
                    r.Id,
                    r.Timestamp,
                    r.HandlerName,
                    r.Report.TotalQueries,
                    OverallScore = r.Report.OverallScore.ToString(),
                    ExecutionTimeMs = r.Report.ExecutionResult.ExecutionTime.TotalMilliseconds,
                    r.Report.ExecutionResult.Success
                }), jsonOptions);
                break;
            }
            case "api/arm":
            {
                if (context.Request.Method != "POST")
                {
                    context.Response.StatusCode = 405;
                    return;
                }

                var body = await JsonSerializer.DeserializeAsync<ArmRequest>(
                    context.Request.Body, jsonOptions);
                if (body is null)
                {
                    context.Response.StatusCode = 400;
                    return;
                }

                var discovery = context.RequestServices.GetRequiredService<IHandlerDiscoveryService>();
                var handlers = discovery.DiscoverHandlers();
                var handler = handlers.FirstOrDefault(h =>
                    h.HandlerFullTypeName == body.HandlerFullTypeName);

                if (handler is null)
                {
                    context.Response.StatusCode = 404;
                    await context.Response.WriteAsync("Handler not found");
                    return;
                }

                var armingService = context.RequestServices.GetRequiredService<IProfilingArmingService>();
                var entry = armingService.Arm(handler);

                context.Response.ContentType = "application/json";
                await JsonSerializer.SerializeAsync(context.Response.Body, new
                {
                    entry.Id,
                    HandlerName = handler.HandlerTypeName,
                    Status = entry.Status.ToString(),
                    entry.ArmedAt
                }, jsonOptions);
                break;
            }
            case var p when p.StartsWith("api/arming-status/"):
            {
                var idStr = p["api/arming-status/".Length..];
                if (!Guid.TryParse(idStr, out var armingId))
                {
                    context.Response.StatusCode = 400;
                    return;
                }

                var armingService = context.RequestServices.GetRequiredService<IProfilingArmingService>();
                var entry = armingService.GetStatus(armingId);

                if (entry is null)
                {
                    context.Response.StatusCode = 404;
                    return;
                }

                context.Response.ContentType = "application/json";
                await JsonSerializer.SerializeAsync(context.Response.Body, new
                {
                    entry.Id,
                    HandlerName = entry.HandlerInfo.HandlerTypeName,
                    Status = entry.Status.ToString(),
                    entry.ArmedAt,
                    entry.ReportId,
                    entry.ErrorMessage
                }, jsonOptions);
                break;
            }
            case var p when p.StartsWith("api/disarm/"):
            {
                if (context.Request.Method != "POST")
                {
                    context.Response.StatusCode = 405;
                    return;
                }

                var idStr = p["api/disarm/".Length..];
                if (!Guid.TryParse(idStr, out var armingId))
                {
                    context.Response.StatusCode = 400;
                    return;
                }

                var armingService = context.RequestServices.GetRequiredService<IProfilingArmingService>();
                armingService.Disarm(armingId);

                context.Response.StatusCode = 200;
                break;
            }
            default:
                context.Response.StatusCode = 404;
                break;
        }
    }

    private async Task HandleLogin(HttpContext context, ProfilerCookieManager cookieManager, string prefix)
    {
        if (cookieManager.IsAuthenticated(context.Request))
        {
            context.Response.Redirect($"{prefix}/dashboard");
            return;
        }

        string? error = null;

        if (context.Request.Method == "POST")
        {
            var form = await context.Request.ReadFormAsync();
            var username = form["username"].ToString();
            var password = form["password"].ToString();

            if (cookieManager.ValidateCredentials(username, password))
            {
                cookieManager.SetAuthCookie(context.Response);
                context.Response.Redirect($"{prefix}/dashboard");
                return;
            }

            error = "Invalid username or password";
        }

        await RenderPage(context, "Login", prefix, BuildLoginPage(prefix, error), isLoginPage: true);
    }

    private async Task HandleDashboard(HttpContext context, string prefix)
    {
        var discovery = context.RequestServices.GetRequiredService<IHandlerDiscoveryService>();
        var store = context.RequestServices.GetRequiredService<IProfilingResultStore>();
        var handlers = discovery.DiscoverHandlers();
        var recentResults = store.GetRecent();

        await RenderPage(context, "Dashboard", prefix, BuildDashboardPage(prefix, handlers, recentResults));
    }

    private async Task HandleProfile(HttpContext context, string prefix)
    {
        var handlerName = context.Request.Query["handler"].ToString();
        var discovery = context.RequestServices.GetRequiredService<IHandlerDiscoveryService>();
        var handlers = discovery.DiscoverHandlers();
        var handler = handlers.FirstOrDefault(h => h.HandlerFullTypeName == handlerName);

        if (handler is null)
        {
            context.Response.Redirect($"{prefix}/dashboard");
            return;
        }

        if (context.Request.Method == "POST")
        {
            var form = await context.Request.ReadFormAsync();
            var parameters = new Dictionary<string, string>();
            foreach (var prop in handler.RequestProperties)
            {
                var value = form[prop.Name].ToString();
                if (!string.IsNullOrEmpty(value))
                    parameters[prop.Name] = value;
            }

            var profiler = context.RequestServices.GetRequiredService<IQueryProfiler>();
            var report = await profiler.ProfileHandlerAsync(handler, parameters);
            context.Response.Redirect($"{prefix}/result/{report.Id}");
            return;
        }

        await RenderPage(context, "Profile Handler", prefix, BuildProfilePage(prefix, handler));
    }

    private async Task HandleResultDetail(HttpContext context, string prefix, string relativePath)
    {
        var idStr = relativePath["result/".Length..];
        if (!Guid.TryParse(idStr, out var id))
        {
            context.Response.StatusCode = 400;
            return;
        }

        var store = context.RequestServices.GetRequiredService<IProfilingResultStore>();
        var report = store.GetById(id);

        if (report is null)
        {
            context.Response.StatusCode = 404;
            await context.Response.WriteAsync("Result not found");
            return;
        }

        await RenderPage(context, "Profiling Result", prefix, BuildResultPage(prefix, report));
    }

    private async Task HandleQueryDetail(HttpContext context, string prefix, string relativePath)
    {
        var parts = relativePath["query/".Length..].Split('/');
        if (parts.Length != 2 || !Guid.TryParse(parts[0], out var reportId) || !int.TryParse(parts[1], out var queryIndex))
        {
            context.Response.StatusCode = 404;
            await RenderPage(context, "Not Found", prefix, $@"
<div class=""empty-state"" style=""margin-top:60px;"">
    <div class=""empty-title"">Invalid Query URL</div>
    <div class=""empty-sub"">The query detail URL is malformed.</div>
    <a href=""{prefix}/dashboard"" class=""btn btn-primary"" style=""margin-top:16px;"">Back to Dashboard</a>
</div>");
            return;
        }

        var store = context.RequestServices.GetRequiredService<IProfilingResultStore>();
        var report = store.GetById(reportId);

        if (report is null)
        {
            context.Response.StatusCode = 404;
            await RenderPage(context, "Not Found", prefix, $@"
<div class=""empty-state"" style=""margin-top:60px;"">
    <div class=""empty-title"">Profiling Result Not Found</div>
    <div class=""empty-sub"">This profiling result may have expired from the in-memory store or the application was restarted. Re-profile the handler to generate a new result.</div>
    <a href=""{prefix}/dashboard"" class=""btn btn-primary"" style=""margin-top:16px;"">Back to Dashboard</a>
</div>");
            return;
        }

        if (queryIndex < 0 || queryIndex >= report.ProfiledQueries.Count)
        {
            context.Response.StatusCode = 404;
            await RenderPage(context, "Not Found", prefix, $@"
<div class=""empty-state"" style=""margin-top:60px;"">
    <div class=""empty-title"">Query Not Found</div>
    <div class=""empty-sub"">Query index {queryIndex} does not exist in this profiling result (total queries: {report.ProfiledQueries.Count}).</div>
    <a href=""{prefix}/result/{reportId}"" class=""btn btn-primary"" style=""margin-top:16px;"">Back to Result</a>
</div>");
            return;
        }

        var query = report.ProfiledQueries[queryIndex];
        await RenderPage(context, "Query Detail", prefix, BuildQueryDetailPage(prefix, report.Id, queryIndex, query));
    }

    private static async Task RenderPage(HttpContext context, string title, string prefix, string bodyContent, bool isLoginPage = false)
    {
        context.Response.ContentType = "text/html; charset=utf-8";
        var template = isLoginPage ? LoginLayoutTemplate : LayoutTemplate;
        var html = template.Replace("{{TITLE}}", title)
            .Replace("{{PREFIX}}", prefix)
            .Replace("{{BODY}}", bodyContent);
        await context.Response.WriteAsync(html);
    }

    #region Page Builders

    private static string BuildLoginPage(string prefix, string? error) => $@"
<div class=""login-container"">
    <div class=""login-card"">
        <div class=""login-logo"">QP</div>
        <h1>MySQL Query Profiler</h1>
        <p class=""login-sub"">Performance Analysis & Database Health</p>
        {(error != null ? $@"<div class=""alert alert-error"">{error}</div>" : "")}
        <form method=""post"" action=""{prefix}/login"">
            <div class=""form-group"">
                <label class=""form-label"">Username</label>
                <input class=""form-input"" type=""text"" name=""username"" required autofocus />
            </div>
            <div class=""form-group"">
                <label class=""form-label"">Password</label>
                <input class=""form-input"" type=""password"" name=""password"" required />
            </div>
            <button type=""submit"" class=""btn btn-primary"" style=""width:100%;margin-top:8px;"">Sign In</button>
        </form>
    </div>
</div>";

    private static string BuildDashboardPage(string prefix, IReadOnlyList<HandlerInfo> handlers, IReadOnlyList<ProfilingResultEntry> recentResults)
    {
        var criticalCount = recentResults.Count(r => r.Report.OverallScore == Analysis.QueryScore.Red);

        var handlerCards = string.Join("", handlers.Select((h, i) => $@"
<div class=""handler-card"" id=""handler-card-{i}"" data-handler-name=""{E(h.HandlerTypeName.ToLowerInvariant())}"" data-request-type=""{E(h.RequestTypeName.ToLowerInvariant())}"" data-response-type=""{E(h.ResponseTypeName.ToLowerInvariant())}"">
    <div class=""handler-card-header"">
        <div class=""handler-card-title"">{E(h.HandlerTypeName)}</div>
    </div>
    <div class=""handler-card-types"">
        <div class=""handler-type-row""><span class=""handler-type-label"">Request</span><code class=""handler-type-value"">{E(h.RequestTypeName)}</code></div>
        <div class=""handler-type-row""><span class=""handler-type-label"">Response</span><code class=""handler-type-value"">{E(h.ResponseTypeName)}</code></div>
    </div>
    <div class=""handler-card-actions"">
        <button class=""btn btn-primary btn-sm arm-btn""
                data-handler=""{E(h.HandlerFullTypeName)}""
                data-row=""{i}""
                onclick=""armHandler(this)"">
            Start Profiling
        </button>
        <span class=""arm-status"" id=""status-{i}"" style=""display:none;"">
            <span class=""spinner""></span>
            <span class=""status-text"">Waiting for request...</span>
            <button class=""btn btn-sm btn-cancel"" onclick=""disarmHandler('{i}')"">Cancel</button>
        </span>
        <a href=""{prefix}/profile?handler={System.Net.WebUtility.UrlEncode(h.HandlerFullTypeName)}"" class=""btn btn-sm"" title=""Advanced: manual parameters"">Advanced</a>
    </div>
</div>"));

        var resultRows = string.Join("", recentResults.Select(r =>
        {
            var scoreClass = r.Report.OverallScore.ToString().ToLower();
            return $@"
<div class=""result-row"" onclick=""window.location.href='{prefix}/result/{r.Id}'"">
    <div class=""result-row-main"">
        <span class=""score-dot score-dot-{scoreClass}""></span>
        <div>
            <div class=""result-handler-name"">{E(r.HandlerName)}</div>
            <div class=""result-meta"">{r.Timestamp:yyyy-MM-dd HH:mm:ss}</div>
        </div>
    </div>
    <div class=""result-row-stats"">
        <span class=""result-stat"">{r.Report.TotalQueries} queries</span>
        <span class=""result-stat"">{r.Report.ExecutionResult.ExecutionTime.TotalMilliseconds:F0}ms</span>
        <span class=""badge badge-{scoreClass}"">{r.Report.OverallScore}</span>
        {(r.Report.ExecutionResult.Success ? "<span class='badge badge-green'>OK</span>" : "<span class='badge badge-red'>FAIL</span>")}
    </div>
</div>";
        }));

        return $@"
<div class=""stats-row"">
    <div class=""stat-card"">
        <div class=""stat-label"">Handlers</div>
        <div class=""stat-value c-accent"">{handlers.Count}</div>
        <div class=""stat-sub"">Discovered MediatR handlers</div>
    </div>
    <div class=""stat-card"">
        <div class=""stat-label"">Profiling Results</div>
        <div class=""stat-value"">{recentResults.Count}</div>
        <div class=""stat-sub"">Recent profiling sessions</div>
    </div>
    <div class=""stat-card"">
        <div class=""stat-label"">Critical Issues</div>
        <div class=""stat-value c-red"">{criticalCount}</div>
        <div class=""stat-sub"">Red-scored results</div>
    </div>
    <div class=""stat-card"">
        <div class=""stat-label"">Active Profiling</div>
        <div class=""stat-value c-green"" id=""active-count"">0</div>
        <div class=""stat-sub"">Armed handlers</div>
    </div>
</div>

<div class=""section-header"">
    <h2>MediatR Handlers</h2>
    <p class=""section-sub"">Click 'Start Profiling' to arm. The next real request triggers profiling automatically.</p>
</div>

<div class=""search-container"">
    <input type=""text"" id=""handlerSearch"" class=""search-input"" placeholder=""Search handlers by name, request type, or response type..."" autocomplete=""off"" />
    <span class=""search-count"" id=""searchCount"">{handlers.Count} handlers</span>
</div>

<div class=""handler-grid"">
    {handlerCards}
    {(handlers.Count == 0 ? @"<div class=""empty-state""><div class=""empty-title"">No handlers discovered</div><div class=""empty-sub"">Make sure your assemblies are registered with MediatR.</div></div>" : "")}
</div>

<div class=""section-header"" style=""margin-top:32px;"">
    <h2>Recent Results</h2>
</div>

<div class=""results-list"">
    {resultRows}
    {(recentResults.Count == 0 ? @"<div class=""empty-state""><div class=""empty-title"">No results yet</div><div class=""empty-sub"">Arm a handler above, then trigger a real request to your application.</div></div>" : "")}
</div>

<div class=""toast-container"" id=""toastContainer""></div>

<script>
var pollingIntervals = {{}};

function armHandler(btn) {{
    var handlerName = btn.getAttribute('data-handler');
    var rowIndex = btn.getAttribute('data-row');
    btn.disabled = true;
    btn.textContent = 'Arming...';

    fetch('{prefix}/api/arm', {{
        method: 'POST',
        headers: {{ 'Content-Type': 'application/json' }},
        body: JSON.stringify({{ handlerFullTypeName: handlerName }})
    }})
    .then(function(resp) {{
        if (!resp.ok) throw new Error('Failed to arm handler');
        return resp.json();
    }})
    .then(function(data) {{
        btn.style.display = 'none';
        var statusEl = document.getElementById('status-' + rowIndex);
        statusEl.style.display = 'inline-flex';
        statusEl.setAttribute('data-arming-id', data.id);
        pollingIntervals[rowIndex] = setInterval(function() {{ pollStatus(rowIndex, data.id); }}, 1500);
        showToast('Handler armed — waiting for request...', 'success');
    }})
    .catch(function(e) {{
        btn.disabled = false;
        btn.textContent = 'Start Profiling';
        showToast('Error: ' + e.message, 'error');
    }});
}}

function pollStatus(rowIndex, armingId) {{
    fetch('{prefix}/api/arming-status/' + armingId)
    .then(function(resp) {{
        if (!resp.ok) return null;
        return resp.json();
    }})
    .then(function(data) {{
        if (!data) return;
        var statusEl = document.getElementById('status-' + rowIndex);
        var textEl = statusEl.querySelector('.status-text');
        if (data.status === 'Capturing') {{
            textEl.textContent = 'Capturing queries...';
        }} else if (data.status === 'Completed') {{
            clearInterval(pollingIntervals[rowIndex]);
            showToast('Profiling complete! Redirecting...', 'success');
            setTimeout(function() {{ window.location.href = '{prefix}/result/' + data.reportId; }}, 500);
        }} else if (data.status === 'Failed') {{
            clearInterval(pollingIntervals[rowIndex]);
            textEl.textContent = 'Failed: ' + data.errorMessage;
            textEl.style.color = 'var(--red)';
            showToast('Profiling failed: ' + data.errorMessage, 'error');
            setTimeout(function() {{ resetRow(rowIndex); }}, 5000);
        }} else if (data.status === 'Disarmed') {{
            clearInterval(pollingIntervals[rowIndex]);
            resetRow(rowIndex);
        }}
    }})
    .catch(function() {{}});
}}

function resetRow(rowIndex) {{
    var statusEl = document.getElementById('status-' + rowIndex);
    statusEl.style.display = 'none';
    var btn = document.querySelector('#handler-card-' + rowIndex + ' .arm-btn');
    if (btn) {{
        btn.style.display = '';
        btn.disabled = false;
        btn.textContent = 'Start Profiling';
    }}
}}

function disarmHandler(rowIndex) {{
    var statusEl = document.getElementById('status-' + rowIndex);
    var armingId = statusEl.getAttribute('data-arming-id');
    clearInterval(pollingIntervals[rowIndex]);
    fetch('{prefix}/api/disarm/' + armingId, {{ method: 'POST' }});
    resetRow(rowIndex);
    showToast('Profiling cancelled', 'success');
}}

function showToast(msg, type) {{
    var container = document.getElementById('toastContainer');
    var t = document.createElement('div');
    t.className = 'toast toast-' + type;
    t.innerHTML = '<span class=""toast-icon"">' + (type === 'success' ? '\u2713' : '\u2717') + '</span> ' + msg;
    container.appendChild(t);
    setTimeout(function() {{ t.style.opacity = '0'; t.style.transition = 'opacity 0.3s'; setTimeout(function() {{ t.remove(); }}, 300); }}, 3000);
}}

(function() {{
    var searchInput = document.getElementById('handlerSearch');
    var searchCount = document.getElementById('searchCount');
    var totalHandlers = {handlers.Count};
    var debounceTimer;
    if (!searchInput) return;
    searchInput.addEventListener('input', function() {{
        clearTimeout(debounceTimer);
        debounceTimer = setTimeout(function() {{
            var query = searchInput.value.toLowerCase().trim();
            var cards = document.querySelectorAll('.handler-card');
            var visibleCount = 0;
            cards.forEach(function(card) {{
                if (!query) {{
                    card.classList.remove('hidden-by-search');
                    visibleCount++;
                    return;
                }}
                var name = card.getAttribute('data-handler-name') || '';
                var req = card.getAttribute('data-request-type') || '';
                var resp = card.getAttribute('data-response-type') || '';
                if (name.indexOf(query) !== -1 || req.indexOf(query) !== -1 || resp.indexOf(query) !== -1) {{
                    card.classList.remove('hidden-by-search');
                    visibleCount++;
                }} else {{
                    card.classList.add('hidden-by-search');
                }}
            }});
            searchCount.textContent = query ? visibleCount + ' of ' + totalHandlers + ' handlers' : totalHandlers + ' handlers';
        }}, 150);
    }});
}})();
</script>";
    }

    private static string BuildProfilePage(string prefix, HandlerInfo handler)
    {
        var fields = string.Join("", handler.RequestProperties.Select(p => $@"
<div class=""form-group"">
    <label class=""form-label"">{p.Name} <span style=""color:var(--text-muted);font-size:11px;text-transform:none;"">({E(p.TypeName)}{(p.IsNullable ? ", optional" : "")})</span></label>
    <input class=""form-input"" name=""{p.Name}"" {(p.IsNullable ? "" : "required")} />
</div>"));

        return $@"
<a href=""{prefix}/dashboard"" class=""btn-back"" style=""margin-bottom:20px;display:inline-block;"">← Back to Dashboard</a>

<div class=""section-header"">
    <h2>Profile: {E(handler.HandlerTypeName)}</h2>
    <p class=""section-sub"">Request: <code>{E(handler.RequestTypeName)}</code> → Response: <code>{E(handler.ResponseTypeName)}</code></p>
</div>

<div class=""profile-form-card"">
    <form method=""post"" action=""{prefix}/profile?handler={System.Net.WebUtility.UrlEncode(handler.HandlerFullTypeName)}"">
        {(handler.RequestProperties.Count > 0 ? $"<h3 style=\"margin-bottom:16px;font-size:14px;color:var(--text-secondary);\">Request Parameters</h3>{fields}" : "<p style='color:var(--text-muted);'>This request has no configurable parameters.</p>")}
        <div style=""margin-top:20px;display:flex;gap:10px;"">
            <button type=""submit"" class=""btn btn-primary"">Execute & Profile</button>
            <a href=""{prefix}/dashboard"" class=""btn"">Cancel</a>
        </div>
    </form>
</div>";
    }

    private static string BuildResultPage(string prefix, ProfilingReport report)
    {
        var scoreClass = report.OverallScore.ToString().ToLower();
        var memoryInfo = report.MemoryMetrics;
        var memoryDisplay = memoryInfo != null ? memoryInfo.FormattedAllocated : "N/A";
        var gcDisplay = memoryInfo != null ? $"G0:{memoryInfo.Gen0Collections} G1:{memoryInfo.Gen1Collections} G2:{memoryInfo.Gen2Collections}" : "N/A";

        var memColor = "c-green";
        var memEval = "eval-good"; var memEvalText = "HEALTHY";
        if (memoryInfo is { AllocatedBytes: > 10 * 1024 * 1024 }) { memColor = "c-red"; memEval = "eval-critical"; memEvalText = "CRITICAL"; }
        else if (memoryInfo is { AllocatedBytes: > 1024 * 1024 }) { memColor = "c-yellow"; memEval = "eval-warning"; memEvalText = "WARNING"; }

        var httpCallCount = report.CapturedHttpCalls.Count;
        var totalExtIo = report.TotalExternalIoTime.TotalMilliseconds;
        var httpErrors = report.CapturedHttpCalls.Count(c => c.StatusCode.HasValue && (c.StatusCode.Value < 200 || c.StatusCode.Value >= 400));
        var httpSlow = report.CapturedHttpCalls.Count(c => c.Duration.TotalMilliseconds > 2000);
        var httpModerate = report.CapturedHttpCalls.Count(c => c.Duration.TotalMilliseconds > 500 && c.Duration.TotalMilliseconds <= 2000);
        var httpFast = httpCallCount - httpErrors - httpSlow - httpModerate;
        var avgHttpMs = httpCallCount > 0 ? report.CapturedHttpCalls.Average(c => c.Duration.TotalMilliseconds) : 0;
        var maxHttpMs = httpCallCount > 0 ? report.CapturedHttpCalls.Max(c => c.Duration.TotalMilliseconds) : 0;

        var httpEval = "eval-good"; var httpEvalText = "HEALTHY";
        if (httpErrors > 0 || httpSlow > 0) { httpEval = "eval-critical"; httpEvalText = "CRITICAL"; }
        else if (httpModerate > 0) { httpEval = "eval-warning"; httpEvalText = "WARNING"; }
        else if (httpCallCount == 0) { httpEval = "eval-info"; httpEvalText = "NONE"; }

        // DB eval
        var dbEval = "eval-good"; var dbEvalText = "HEALTHY";
        if (report.RedCount > 0 || report.NplusOneGroups.Count > 0) { dbEval = "eval-critical"; dbEvalText = "CRITICAL"; }
        else if (report.YellowCount > 0) { dbEval = "eval-warning"; dbEvalText = "WARNING"; }
        else if (report.TotalQueries == 0) { dbEval = "eval-info"; dbEvalText = "NONE"; }

        var uniqueTables = report.ProfiledQueries
            .Where(q => q.ExplainResult?.Table != null)
            .Select(q => q.ExplainResult!.Table!)
            .Distinct().ToList();
        var fullScans = report.ProfiledQueries.Count(q => q.ExplainResult is { IsFullTableScan: true });
        var filesorts = report.ProfiledQueries.Count(q => q.ExplainResult is { UsesFilesort: true });
        var tempTables = report.ProfiledQueries.Count(q => q.ExplainResult is { UsesTemporaryTable: true });
        var totalDbMs = report.TotalDatabaseTime.TotalMilliseconds;
        var handlerMs = report.ExecutionResult.ExecutionTime.TotalMilliseconds;
        var dbPct = handlerMs > 0 ? (totalDbMs / handlerMs * 100) : 0;
        var extIoPct = handlerMs > 0 ? (totalExtIo / handlerMs * 100) : 0;
        var appPct = Math.Max(0, 100 - dbPct - extIoPct);

        // --- Tab badge colors ---
        var dbBadgeClass = report.RedCount > 0 || report.NplusOneGroups.Count > 0 ? "tab-badge-red" : report.YellowCount > 0 ? "tab-badge-yellow" : "tab-badge-green";
        var httpBadgeClass = httpErrors > 0 || httpSlow > 0 ? "tab-badge-red" : httpModerate > 0 ? "tab-badge-yellow" : "tab-badge-green";
        var memBadgeClass = memoryInfo is { AllocatedBytes: > 10 * 1024 * 1024 } ? "tab-badge-red" : memoryInfo is { AllocatedBytes: > 1024 * 1024 } ? "tab-badge-yellow" : "tab-badge-green";

        // ===== TAB 1: Overview / Insights =====
        var overallEval = "eval-good"; var overallEvalText = "GOOD";
        if (report.OverallScore == Analysis.QueryScore.Red || httpErrors > 0 || httpSlow > 0 || memoryInfo is { AllocatedBytes: > 10 * 1024 * 1024 }) { overallEval = "eval-critical"; overallEvalText = "NEEDS ATTENTION"; }
        else if (report.OverallScore == Analysis.QueryScore.Yellow || httpModerate > 0 || memoryInfo is { AllocatedBytes: > 1024 * 1024 }) { overallEval = "eval-warning"; overallEvalText = "COULD IMPROVE"; }

        // Collect all non-green suggestions for insights
        var criticalSuggestions = report.ProfiledQueries.SelectMany(q => q.Suggestions).Where(s => s.Severity == Analysis.QueryScore.Red).ToList();
        var warningSuggestions = report.ProfiledQueries.SelectMany(q => q.Suggestions).Where(s => s.Severity == Analysis.QueryScore.Yellow).ToList();

        // ===== TAB 2: DB Queries =====
        var queryCards = string.Join("", report.ProfiledQueries.Select((q, i) =>
        {
            var qScore = q.OverallScore.ToString().ToLower();
            var suggestions = string.Join("", q.Suggestions.Select(s =>
                $@"<div class=""suggestion suggestion-{s.Severity.ToString().ToLower()}""><span class=""suggestion-category-inline"">{E(s.Category)}</span><strong>{E(s.Title)}</strong>: {E(s.Recommendation)}</div>"));

            return $@"
<div class=""query-card query-card-{qScore}"">
    <div class=""query-card-header"">
        <div class=""query-card-left"">
            <span class=""badge badge-{qScore}"">{q.OverallScore}</span>
            <span class=""query-time"">{q.Metrics.ExecutionTime.TotalMilliseconds:F2}ms</span>
        </div>
        <a href=""{prefix}/query/{report.Id}/{i}"" class=""btn btn-sm"">Details</a>
    </div>
    <pre class=""sql"">{E(TruncateSql(q.CapturedQuery.Sql, 200))}</pre>
    {(q.NplusOneGroup != null ? $@"<div class=""alert alert-warning"">N+1 Detected: {q.NplusOneGroup.Occurrences} similar queries</div>" : "")}
    {(q.ExplainResult != null ? $@"<div class=""explain-summary"">
        Access: <code>{q.ExplainResult.AccessType ?? "N/A"}</code> |
        Table: <code>{q.ExplainResult.Table ?? "N/A"}</code> |
        Key: <code>{q.ExplainResult.KeyUsed ?? "none"}</code> |
        Rows: {q.ExplainResult.RowsExamined?.ToString("N0") ?? "N/A"}
        {(q.ExplainResult.QueryCost.HasValue ? $"| Cost: {q.ExplainResult.QueryCost:F1}" : "")}
    </div>" : "")}
    {(suggestions.Length > 0 ? $"<div class=\"suggestions\">{suggestions}</div>" : "")}
</div>";
        }));

        var nplusOneCards = string.Join("", report.NplusOneGroups.Select(g => $@"
<div class=""nplusone-card"">
    <div class=""nplusone-header"">
        <span class=""badge badge-red"">N+1</span>
        <span>{g.Occurrences} occurrences</span>
    </div>
    <pre class=""sql"">{E(TruncateSql(g.NormalizedSql, 200))}</pre>
</div>"));

        // ===== TAB 3: External HTTP =====
        var httpCallCards = string.Join("", report.CapturedHttpCalls.Select(c =>
        {
            var isError = c.StatusCode.HasValue && (c.StatusCode.Value < 200 || c.StatusCode.Value >= 400);
            var isSlow = c.Duration.TotalMilliseconds > 2000;
            var isModerateCall = c.Duration.TotalMilliseconds > 500;

            string callColor, callBadgeClass, callBadgeText;
            if (isError || isSlow) { callColor = "red"; callBadgeClass = "badge-red"; callBadgeText = isError ? "ERROR" : "SLOW"; }
            else if (isModerateCall || (c.StatusCode.HasValue && (c.StatusCode.Value < 200 || c.StatusCode.Value >= 300))) { callColor = "blue"; callBadgeClass = "badge-blue"; callBadgeText = "MODERATE"; }
            else { callColor = "green"; callBadgeClass = "badge-green"; callBadgeText = "OK"; }

            var statusColor = !c.StatusCode.HasValue ? "" :
                c.StatusCode.Value >= 200 && c.StatusCode.Value < 300 ? "c-green" :
                c.StatusCode.Value >= 300 && c.StatusCode.Value < 400 ? "c-blue" : "c-red";

            return $@"
<div class=""http-call-card http-call-{callColor}"">
    <div class=""http-call-header"">
        <span class=""http-method"">{E(c.Method)}</span>
        <code class=""http-url"">{E(c.Url)}</code>
        <span class=""badge {callBadgeClass}"">{callBadgeText}</span>
    </div>
    <div class=""http-call-stats"">
        <span class=""http-stat c-{callColor}"">{c.Duration.TotalMilliseconds:F0}ms</span>
        <span class=""http-stat {statusColor}"">Status: {c.StatusCode?.ToString() ?? "N/A"}</span>
    </div>
</div>";
        }));

        // Group HTTP calls by host for analysis
        var httpByHost = report.CapturedHttpCalls
            .Select(c => { try { return new Uri(c.Url).Host; } catch { return "unknown"; } })
            .GroupBy(h => h)
            .OrderByDescending(g => g.Count())
            .ToList();
        var httpHostBreakdown = string.Join("", httpByHost.Select(g =>
            $"<div style=\"display:flex;justify-content:space-between;padding:6px 0;border-bottom:1px solid var(--border);font-size:12px;\"><code>{E(g.Key)}</code><span>{g.Count()} calls</span></div>"));

        // ===== TAB 4: Memory =====
        var memAllocKB = memoryInfo != null ? memoryInfo.AllocatedBytes / 1024.0 : 0;
        var memPerQuery = report.TotalQueries > 0 && memoryInfo != null ? memoryInfo.AllocatedBytes / (double)report.TotalQueries : 0;
        var memPerQueryDisplay = memPerQuery switch { < 1024 => $"{memPerQuery:F0} B", < 1024 * 1024 => $"{memPerQuery / 1024:F1} KB", _ => $"{memPerQuery / (1024 * 1024):F1} MB" };
        var gcTotal = memoryInfo != null ? memoryInfo.Gen0Collections + memoryInfo.Gen1Collections + memoryInfo.Gen2Collections : 0;
        var gcEval = "eval-good"; var gcEvalText = "NO GC PRESSURE";
        if (memoryInfo is { Gen2Collections: > 0 }) { gcEval = "eval-critical"; gcEvalText = "GEN 2 COLLECTED"; }
        else if (memoryInfo is { Gen1Collections: > 0 }) { gcEval = "eval-warning"; gcEvalText = "GEN 1 ACTIVITY"; }
        else if (gcTotal > 0) { gcEval = "eval-info"; gcEvalText = "MINOR GC"; }

        return $@"
<a href=""{prefix}/dashboard"" class=""btn-back"" style=""margin-bottom:20px;display:inline-block;"">← Back to Dashboard</a>

<div class=""section-header"">
    <h2>{E(report.HandlerInfo.HandlerTypeName)}</h2>
    <p class=""section-sub"">{report.Timestamp:yyyy-MM-dd HH:mm:ss} | {(report.ExecutionResult.Success ? "Success" : "Failed")}</p>
</div>

{(report.ExecutionResult.Success ? "" : $@"<div class=""alert alert-error"">Handler execution failed: {E(report.ExecutionResult.ErrorMessage)}</div>")}

<div class=""stats-row"">
    <div class=""stat-card"">
        <div class=""stat-label"">Execution Time</div>
        <div class=""stat-value"">{handlerMs:F0}<span class=""stat-unit"">ms</span></div>
        <div class=""stat-sub"">Total handler time</div>
    </div>
    <div class=""stat-card"">
        <div class=""stat-label"">Memory Allocated</div>
        <div class=""stat-value {memColor}"">{memoryDisplay}</div>
        <div class=""stat-sub"">{gcDisplay}</div>
    </div>
    <div class=""stat-card"">
        <div class=""stat-label"">DB Queries</div>
        <div class=""stat-value"">{report.TotalQueries}</div>
        <div class=""stat-sub"">{totalDbMs:F0}ms total DB time</div>
    </div>
    <div class=""stat-card"">
        <div class=""stat-label"">HTTP Calls</div>
        <div class=""stat-value"">{httpCallCount}</div>
        <div class=""stat-sub"">{totalExtIo:F0}ms external I/O</div>
    </div>
</div>

<div class=""score-row"">
    <div class=""score-card"">
        <span class=""score-badge badge-{scoreClass}"">{report.OverallScore}</span>
        <span class=""score-label"">Overall Score</span>
    </div>
    <div class=""score-detail"">
        <span class=""score-count c-green"">{report.GreenCount} Green</span>
        <span class=""score-count c-yellow"">{report.YellowCount} Yellow</span>
        <span class=""score-count c-red"">{report.RedCount} Red</span>
        {(report.NplusOneGroups.Count > 0 ? $"<span class=\"score-count c-red\">{report.NplusOneGroups.Count} N+1</span>" : "")}
    </div>
</div>

<!-- ========== TABS ========== -->
<div class=""tabs-container"">
    <div class=""tab-bar"">
        <button class=""tab-btn active"" onclick=""switchTab(event, 'tab-overview')"">Overview<span class=""tab-badge {(overallEval == "eval-critical" ? "tab-badge-red" : overallEval == "eval-warning" ? "tab-badge-yellow" : "tab-badge-green")}"">{overallEvalText}</span></button>
        <button class=""tab-btn"" onclick=""switchTab(event, 'tab-queries')"">DB Queries<span class=""tab-badge {dbBadgeClass}"">{report.TotalQueries}</span></button>
        <button class=""tab-btn"" onclick=""switchTab(event, 'tab-http')"">External HTTP<span class=""tab-badge {httpBadgeClass}"">{httpCallCount}</span></button>
        <button class=""tab-btn"" onclick=""switchTab(event, 'tab-memory')"">Memory<span class=""tab-badge {memBadgeClass}"">{memoryDisplay}</span></button>
        <button class=""tab-btn"" onclick=""switchTab(event, 'tab-insights')"">Insights<span class=""tab-badge {(criticalSuggestions.Count > 0 ? "tab-badge-red" : warningSuggestions.Count > 0 ? "tab-badge-yellow" : "tab-badge-green")}"">{criticalSuggestions.Count + warningSuggestions.Count}</span></button>
    </div>

    <!-- ===== OVERVIEW TAB ===== -->
    <div class=""tab-panel active"" id=""tab-overview"">
        <div class=""section-header""><h2>Execution Timeline</h2></div>
        <div class=""timeline-bar"">
            {(dbPct > 0 ? $"<div class=\"timeline-segment\" style=\"width:{dbPct:F1}%;background:var(--accent);\">{(dbPct > 8 ? $"DB {dbPct:F0}%" : "")}</div>" : "")}
            {(extIoPct > 0 ? $"<div class=\"timeline-segment\" style=\"width:{extIoPct:F1}%;background:var(--blue);\">{(extIoPct > 8 ? $"HTTP {extIoPct:F0}%" : "")}</div>" : "")}
            {(appPct > 0 ? $"<div class=\"timeline-segment\" style=\"width:{appPct:F1}%;background:var(--border);\">{(appPct > 8 ? $"App {appPct:F0}%" : "")}</div>" : "")}
        </div>
        <div class=""timeline-legend"">
            <div class=""timeline-legend-item""><div class=""timeline-dot"" style=""background:var(--accent)""></div>Database: {totalDbMs:F0}ms ({dbPct:F0}%)</div>
            <div class=""timeline-legend-item""><div class=""timeline-dot"" style=""background:var(--blue)""></div>External HTTP: {totalExtIo:F0}ms ({extIoPct:F0}%)</div>
            <div class=""timeline-legend-item""><div class=""timeline-dot"" style=""background:var(--border)""></div>Application: {Math.Max(0, handlerMs - totalDbMs - totalExtIo):F0}ms ({appPct:F0}%)</div>
        </div>

        <div class=""insight-grid"">
            <div class=""insight-card insight-card-{(dbEval == "eval-critical" ? "red" : dbEval == "eval-warning" ? "yellow" : "green")}"">
                <div class=""insight-header"">
                    <span class=""insight-title"">Database Health</span>
                    <span class=""insight-eval {dbEval}"">{dbEvalText}</span>
                </div>
                <div class=""insight-value"">{report.TotalQueries} <span style=""font-size:13px;font-weight:400;color:var(--text-muted)"">queries</span></div>
                <div class=""insight-sub"">
                    {totalDbMs:F0}ms total | {(report.TotalQueries > 0 ? $"{totalDbMs / report.TotalQueries:F1}" : "0")}ms avg per query<br/>
                    {uniqueTables.Count} tables accessed | {fullScans} full scans | {report.NplusOneGroups.Count} N+1 patterns
                </div>
            </div>
            <div class=""insight-card insight-card-{(httpEval == "eval-critical" ? "red" : httpEval == "eval-warning" ? "yellow" : httpCallCount > 0 ? "blue" : "green")}"">
                <div class=""insight-header"">
                    <span class=""insight-title"">External HTTP</span>
                    <span class=""insight-eval {httpEval}"">{httpEvalText}</span>
                </div>
                <div class=""insight-value"">{httpCallCount} <span style=""font-size:13px;font-weight:400;color:var(--text-muted)"">calls</span></div>
                <div class=""insight-sub"">
                    {totalExtIo:F0}ms total | {avgHttpMs:F0}ms avg | {maxHttpMs:F0}ms max<br/>
                    {httpFast} fast | {httpModerate} moderate | {httpSlow} slow | {httpErrors} errors
                </div>
            </div>
            <div class=""insight-card insight-card-{(memEval == "eval-critical" ? "red" : memEval == "eval-warning" ? "yellow" : "green")}"">
                <div class=""insight-header"">
                    <span class=""insight-title"">Memory Impact</span>
                    <span class=""insight-eval {memEval}"">{memEvalText}</span>
                </div>
                <div class=""insight-value {memColor}"">{memoryDisplay}</div>
                <div class=""insight-sub"">
                    {memPerQueryDisplay} per query | {gcTotal} GC collections<br/>
                    Gen0: {memoryInfo?.Gen0Collections ?? 0} | Gen1: {memoryInfo?.Gen1Collections ?? 0} | Gen2: {memoryInfo?.Gen2Collections ?? 0}
                </div>
            </div>
            <div class=""insight-card insight-card-{(overallEval == "eval-critical" ? "red" : overallEval == "eval-warning" ? "yellow" : "green")}"">
                <div class=""insight-header"">
                    <span class=""insight-title"">Overall Evaluation</span>
                    <span class=""insight-eval {overallEval}"">{overallEvalText}</span>
                </div>
                <div class=""insight-value"">{report.OverallScore}</div>
                <div class=""insight-sub"">
                    {criticalSuggestions.Count} critical issues | {warningSuggestions.Count} warnings<br/>
                    {filesorts} filesorts | {tempTables} temp tables | {fullScans} full scans
                </div>
            </div>
        </div>

        {(criticalSuggestions.Count > 0 ? $@"
        <div class=""section-header""><h2>Critical Issues ({criticalSuggestions.Count})</h2></div>
        {string.Join("", criticalSuggestions.Take(5).Select(s =>
            $@"<div class=""suggestion suggestion-red""><span class=""suggestion-category-inline"">{E(s.Category)}</span><strong>{E(s.Title)}</strong>: {E(TruncateSql(s.Recommendation, 200))}</div>"))}" : "")}
    </div>

    <!-- ===== DB QUERIES TAB ===== -->
    <div class=""tab-panel"" id=""tab-queries"">
        <div class=""insight-grid"" style=""grid-template-columns:repeat(4,1fr);"">
            <div class=""insight-card insight-card-{(fullScans > 0 ? "red" : "green")}"">
                <div class=""insight-header""><span class=""insight-title"">Full Table Scans</span><span class=""insight-eval {(fullScans > 0 ? "eval-critical" : "eval-good")}"">{(fullScans > 0 ? "BAD" : "GOOD")}</span></div>
                <div class=""insight-value"">{fullScans}</div>
            </div>
            <div class=""insight-card insight-card-{(filesorts > 0 ? "yellow" : "green")}"">
                <div class=""insight-header""><span class=""insight-title"">Filesorts</span><span class=""insight-eval {(filesorts > 0 ? "eval-warning" : "eval-good")}"">{(filesorts > 0 ? "DETECTED" : "NONE")}</span></div>
                <div class=""insight-value"">{filesorts}</div>
            </div>
            <div class=""insight-card insight-card-{(tempTables > 0 ? "yellow" : "green")}"">
                <div class=""insight-header""><span class=""insight-title"">Temp Tables</span><span class=""insight-eval {(tempTables > 0 ? "eval-warning" : "eval-good")}"">{(tempTables > 0 ? "DETECTED" : "NONE")}</span></div>
                <div class=""insight-value"">{tempTables}</div>
            </div>
            <div class=""insight-card insight-card-{(report.NplusOneGroups.Count > 0 ? "red" : "green")}"">
                <div class=""insight-header""><span class=""insight-title"">N+1 Patterns</span><span class=""insight-eval {(report.NplusOneGroups.Count > 0 ? "eval-critical" : "eval-good")}"">{(report.NplusOneGroups.Count > 0 ? "DETECTED" : "NONE")}</span></div>
                <div class=""insight-value"">{report.NplusOneGroups.Count}</div>
            </div>
        </div>

        {(nplusOneCards.Length > 0 ? $"<div class=\"section-header\"><h2>N+1 Query Patterns</h2></div>{nplusOneCards}" : "")}

        <div class=""section-header""><h2>All Queries ({report.TotalQueries})</h2></div>
        {queryCards}
        {(report.TotalQueries == 0 ? "<div class=\"empty-state\"><div class=\"empty-title\">No queries captured</div><div class=\"empty-sub\">The handler did not execute any database queries during this profiling session.</div></div>" : "")}
    </div>

    <!-- ===== EXTERNAL HTTP TAB ===== -->
    <div class=""tab-panel"" id=""tab-http"">
        <div class=""insight-grid"">
            <div class=""insight-card insight-card-{(httpEval == "eval-critical" ? "red" : httpEval == "eval-warning" ? "yellow" : "blue")}"">
                <div class=""insight-header"">
                    <span class=""insight-title"">HTTP Performance</span>
                    <span class=""insight-eval {httpEval}"">{httpEvalText}</span>
                </div>
                <div class=""insight-value"">{totalExtIo:F0}<span style=""font-size:13px;font-weight:400;color:var(--text-muted)"">ms total</span></div>
                <div class=""insight-sub"">
                    {httpCallCount} calls | avg {avgHttpMs:F0}ms | max {maxHttpMs:F0}ms<br/>
                    {(httpErrors > 0 ? $"<span style=\"color:var(--red)\">{httpErrors} errors</span> | " : "")}{(httpSlow > 0 ? $"<span style=\"color:var(--red)\">{httpSlow} slow (>2s)</span> | " : "")}{httpModerate} moderate | {httpFast} fast
                </div>
            </div>
            <div class=""insight-card insight-card-blue"">
                <div class=""insight-header"">
                    <span class=""insight-title"">I/O Budget</span>
                    <span class=""insight-eval {(extIoPct > 50 ? "eval-critical" : extIoPct > 25 ? "eval-warning" : "eval-info")}"">{extIoPct:F0}% OF TIME</span>
                </div>
                <div class=""insight-value"">{extIoPct:F0}<span style=""font-size:13px;font-weight:400;color:var(--text-muted)"">%</span></div>
                <div class=""insight-sub"">
                    External HTTP uses {extIoPct:F0}% of total handler execution time ({totalExtIo:F0}ms of {handlerMs:F0}ms).<br/>
                    {(extIoPct > 50 ? "External I/O dominates this handler. Consider caching, parallelizing, or reducing HTTP calls." : extIoPct > 25 ? "Significant portion of time spent on external I/O." : "External I/O is within normal range.")}
                </div>
            </div>
        </div>

        {(httpByHost.Count > 0 ? $@"
        <div class=""section-header""><h2>Requests by Host</h2></div>
        <div class=""memory-card"" style=""margin-bottom:20px;"">{httpHostBreakdown}</div>" : "")}

        {(httpCallCount > 0 ? $@"
        <div class=""section-header""><h2>All HTTP Calls ({httpCallCount})</h2></div>
        {httpCallCards}" : "<div class=\"empty-state\"><div class=\"empty-title\">No external HTTP calls</div><div class=\"empty-sub\">The handler did not make any outbound HTTP requests during this profiling session.</div></div>")}

        {(httpCallCount > 0 ? $@"
        <div class=""section-header"" style=""margin-top:20px;""><h2>HTTP Analysis</h2></div>
        <div class=""insight-grid"" style=""grid-template-columns:1fr;"">
            {(httpErrors > 0 ? $@"<div class=""insight-card insight-card-red"">
                <div class=""insight-header""><span class=""insight-title"">HTTP Errors Detected</span><span class=""insight-eval eval-critical"">CRITICAL</span></div>
                <div class=""insight-sub"">{httpErrors} HTTP call(s) returned error status codes (4xx/5xx). This may indicate downstream service issues, authentication failures, or misconfigured endpoints. Failed HTTP calls still consume network round-trip time and can cause cascading failures if not handled with circuit breakers or retries.</div>
            </div>" : "")}
            {(httpSlow > 0 ? $@"<div class=""insight-card insight-card-red"">
                <div class=""insight-header""><span class=""insight-title"">Slow HTTP Calls (&gt;2s)</span><span class=""insight-eval eval-critical"">CRITICAL</span></div>
                <div class=""insight-sub"">{httpSlow} HTTP call(s) exceeded 2 seconds. Slow external calls block the handler thread and increase API response time. Fix: (1) Set HttpClient timeouts to fail fast. (2) Use caching (IMemoryCache/IDistributedCache) for frequently accessed external data. (3) Use Polly for retry policies with exponential backoff. (4) Consider parallelizing independent HTTP calls with Task.WhenAll().</div>
            </div>" : "")}
            {(httpModerate > 0 ? $@"<div class=""insight-card insight-card-yellow"">
                <div class=""insight-header""><span class=""insight-title"">Moderate HTTP Calls (500ms-2s)</span><span class=""insight-eval eval-warning"">WARNING</span></div>
                <div class=""insight-sub"">{httpModerate} HTTP call(s) took between 500ms and 2 seconds. While not critical, these add up. If multiple moderate calls are sequential, they compound the total latency. Consider: (1) Parallelizing independent calls. (2) Caching responses that don't change frequently. (3) Using HTTP/2 for multiplexed connections to the same host.</div>
            </div>" : "")}
            {(httpCallCount > 0 && httpErrors == 0 && httpSlow == 0 && httpModerate == 0 ? $@"<div class=""insight-card insight-card-green"">
                <div class=""insight-header""><span class=""insight-title"">All HTTP Calls Healthy</span><span class=""insight-eval eval-good"">GOOD</span></div>
                <div class=""insight-sub"">All {httpCallCount} external HTTP calls completed within acceptable thresholds (&lt;500ms) with successful status codes.</div>
            </div>" : "")}
        </div>" : "")}
    </div>

    <!-- ===== MEMORY TAB ===== -->
    <div class=""tab-panel"" id=""tab-memory"">
        <div class=""insight-grid"">
            <div class=""insight-card insight-card-{(memEval == "eval-critical" ? "red" : memEval == "eval-warning" ? "yellow" : "green")}"">
                <div class=""insight-header"">
                    <span class=""insight-title"">Heap Allocation</span>
                    <span class=""insight-eval {memEval}"">{memEvalText}</span>
                </div>
                <div class=""insight-value {memColor}"">{memoryDisplay}</div>
                <div class=""insight-sub"">
                    Total bytes allocated on the managed heap during handler execution.
                    {(memoryInfo is { AllocatedBytes: > 10 * 1024 * 1024 } ? "This is very high — EF Core is materializing a large number of objects. Use .Select() projections, pagination, or streaming." : memoryInfo is { AllocatedBytes: > 1024 * 1024 } ? "Moderate allocation. Consider .AsNoTracking() or .Select() to reduce object creation." : "Allocation is within healthy range.")}
                </div>
            </div>
            <div class=""insight-card insight-card-{(gcEval == "eval-critical" ? "red" : gcEval == "eval-warning" ? "yellow" : "green")}"">
                <div class=""insight-header"">
                    <span class=""insight-title"">GC Pressure</span>
                    <span class=""insight-eval {gcEval}"">{gcEvalText}</span>
                </div>
                <div class=""insight-value"">{gcTotal} <span style=""font-size:13px;font-weight:400;color:var(--text-muted)"">collections</span></div>
                <div class=""insight-sub"">
                    Gen 0: {memoryInfo?.Gen0Collections ?? 0} | Gen 1: {memoryInfo?.Gen1Collections ?? 0} | Gen 2: {memoryInfo?.Gen2Collections ?? 0}<br/>
                    {(memoryInfo is { Gen2Collections: > 0 } ? "Gen 2 collections detected! These pause ALL threads and are the most expensive GC event. This handler allocates enough long-lived objects to trigger a full GC. Reduce large object allocations and entity materialization." : memoryInfo is { Gen1Collections: > 0 } ? "Gen 1 activity indicates objects surviving past the nursery. Some objects are living long enough to be promoted. Consider reducing the number of tracked entities." : "No significant GC pressure detected.")}
                </div>
            </div>
        </div>

        <div class=""memory-card"">
            <div class=""section-header"" style=""margin-bottom:14px;""><h2>Memory Breakdown</h2></div>
            <div class=""memory-grid"">
                <div class=""memory-stat""><div class=""memory-stat-val {memColor}"">{memoryDisplay}</div><div class=""memory-stat-label"">Total Allocated</div></div>
                <div class=""memory-stat""><div class=""memory-stat-val"">{memPerQueryDisplay}</div><div class=""memory-stat-label"">Per Query Avg</div></div>
                <div class=""memory-stat""><div class=""memory-stat-val"">{memoryInfo?.Gen0Collections ?? 0}</div><div class=""memory-stat-label"">Gen 0 GC</div></div>
                <div class=""memory-stat""><div class=""memory-stat-val {(memoryInfo is { Gen2Collections: > 0 } ? "c-red" : "")}"">{memoryInfo?.Gen2Collections ?? 0}</div><div class=""memory-stat-label"">Gen 2 GC</div></div>
            </div>
        </div>

        <div class=""section-header""><h2>Memory Analysis</h2></div>
        <div class=""insight-grid"" style=""grid-template-columns:1fr;"">
            {(memoryInfo is { AllocatedBytes: > 10 * 1024 * 1024 } ? $@"<div class=""insight-card insight-card-red"">
                <div class=""insight-header""><span class=""insight-title"">Excessive Memory Allocation</span><span class=""insight-eval eval-critical"">CRITICAL</span></div>
                <div class=""insight-sub"">This handler allocated {memoryDisplay} of managed heap memory. With EF Core, each entity is materialized as a .NET object (~100-500 bytes). At this level, you're likely loading tens of thousands of entities. Fix: (1) Use pagination (.Skip/.Take). (2) Use .Select() to project only needed columns. (3) Use .AsNoTracking() to skip change tracking. (4) For batch processing, use .AsAsyncEnumerable() to stream instead of loading all at once. (5) Consider raw SQL with a DataReader for very large datasets.</div>
            </div>" : "")}
            {(memoryInfo is { AllocatedBytes: > 1024 * 1024 and <= 10 * 1024 * 1024 } ? $@"<div class=""insight-card insight-card-yellow"">
                <div class=""insight-header""><span class=""insight-title"">Moderate Memory Allocation</span><span class=""insight-eval eval-warning"">WARNING</span></div>
                <div class=""insight-sub"">This handler allocated {memoryDisplay} of managed heap memory. While not critical, this is above the 1MB threshold. Consider: (1) Review if all loaded entities are necessary. (2) Use .Select() projections to load only required columns. (3) Ensure .AsNoTracking() is used for read-only queries.</div>
            </div>" : "")}
            {(memoryInfo is { AllocatedBytes: <= 1024 * 1024 } or null ? $@"<div class=""insight-card insight-card-green"">
                <div class=""insight-header""><span class=""insight-title"">Memory Usage Healthy</span><span class=""insight-eval eval-good"">GOOD</span></div>
                <div class=""insight-sub"">Memory allocation is within healthy bounds ({memoryDisplay}). The handler is efficiently managing object creation.</div>
            </div>" : "")}
            {(memoryInfo is { Gen2Collections: > 0 } ? $@"<div class=""insight-card insight-card-red"">
                <div class=""insight-header""><span class=""insight-title"">Gen 2 Garbage Collection</span><span class=""insight-eval eval-critical"">CRITICAL</span></div>
                <div class=""insight-sub"">Gen 2 GC was triggered {memoryInfo.Gen2Collections} time(s) during this handler. Gen 2 collections are 'stop-the-world' events that pause ALL threads in the application. This is caused by large or long-lived objects being allocated. In a web app, Gen 2 GC during a request means ALL concurrent requests are briefly paused. Fix: reduce the number of entities loaded, avoid large arrays/lists, and use object pooling for frequently allocated objects.</div>
            </div>" : "")}
        </div>
    </div>

    <!-- ===== INSIGHTS TAB ===== -->
    <div class=""tab-panel"" id=""tab-insights"">
        <div class=""section-header""><h2>Performance Insights</h2></div>
        <div class=""insight-grid"" style=""grid-template-columns:1fr;"">
            {(dbPct > 70 ? $@"<div class=""insight-card insight-card-red"">
                <div class=""insight-header""><span class=""insight-title"">Database-Bound Handler</span><span class=""insight-eval eval-critical"">CRITICAL</span></div>
                <div class=""insight-sub"">This handler spends {dbPct:F0}% of its time on database operations ({totalDbMs:F0}ms of {handlerMs:F0}ms). It is database-bound — optimizing queries will have the biggest impact on response time. Focus on reducing full table scans, adding missing indexes, and eliminating N+1 patterns.</div>
            </div>" : dbPct > 40 ? $@"<div class=""insight-card insight-card-yellow"">
                <div class=""insight-header""><span class=""insight-title"">Significant Database Time</span><span class=""insight-eval eval-warning"">MODERATE</span></div>
                <div class=""insight-sub"">This handler spends {dbPct:F0}% of its time on database operations. While not dominant, database optimization would improve response time. Check the DB Queries tab for optimization opportunities.</div>
            </div>" : $@"<div class=""insight-card insight-card-green"">
                <div class=""insight-header""><span class=""insight-title"">Database Usage</span><span class=""insight-eval eval-good"">GOOD</span></div>
                <div class=""insight-sub"">Database operations account for only {dbPct:F0}% of handler time. Database is not the bottleneck for this handler.</div>
            </div>")}

            {(extIoPct > 50 ? $@"<div class=""insight-card insight-card-red"">
                <div class=""insight-header""><span class=""insight-title"">External I/O Bound Handler</span><span class=""insight-eval eval-critical"">CRITICAL</span></div>
                <div class=""insight-sub"">External HTTP calls consume {extIoPct:F0}% of handler time ({totalExtIo:F0}ms). This handler is I/O-bound on external services. Fix: (1) Cache external responses. (2) Parallelize independent calls with Task.WhenAll(). (3) Implement circuit breakers with Polly. (4) Consider async background processing for non-critical external calls.</div>
            </div>" : extIoPct > 20 ? $@"<div class=""insight-card insight-card-yellow"">
                <div class=""insight-header""><span class=""insight-title"">Notable External I/O</span><span class=""insight-eval eval-warning"">MODERATE</span></div>
                <div class=""insight-sub"">External HTTP calls use {extIoPct:F0}% of handler time. Consider caching or parallelizing these calls for better performance.</div>
            </div>" : httpCallCount > 0 ? $@"<div class=""insight-card insight-card-green"">
                <div class=""insight-header""><span class=""insight-title"">External I/O</span><span class=""insight-eval eval-good"">GOOD</span></div>
                <div class=""insight-sub"">External HTTP calls account for only {extIoPct:F0}% of handler time. External I/O is not a bottleneck.</div>
            </div>" : "")}

            {(report.TotalQueries > 10 ? $@"<div class=""insight-card insight-card-yellow"">
                <div class=""insight-header""><span class=""insight-title"">High Query Count</span><span class=""insight-eval eval-warning"">WARNING</span></div>
                <div class=""insight-sub"">This handler executes {report.TotalQueries} database queries. A high query count often indicates missing eager loading (.Include()) or N+1 patterns. Each query incurs network round-trip overhead (~0.5-2ms). With {report.TotalQueries} queries, round-trip latency alone adds ~{report.TotalQueries * 1.0:F0}ms overhead. Consider batching or using .Include() to reduce the number of round-trips.</div>
            </div>" : report.TotalQueries > 5 ? $@"<div class=""insight-card insight-card-blue"">
                <div class=""insight-header""><span class=""insight-title"">Query Count</span><span class=""insight-eval eval-info"">INFO</span></div>
                <div class=""insight-sub"">This handler executes {report.TotalQueries} queries. This is a moderate count. Ensure .Include() is used for related data to avoid unnecessary extra queries.</div>
            </div>" : "")}

            {(uniqueTables.Count > 0 ? $@"<div class=""insight-card insight-card-blue"">
                <div class=""insight-header""><span class=""insight-title"">Tables Accessed</span><span class=""insight-eval eval-info"">{uniqueTables.Count} TABLES</span></div>
                <div class=""insight-sub"">This handler accesses {uniqueTables.Count} unique table(s): {string.Join(", ", uniqueTables.Select(t => $"<code>{E(t)}</code>"))}.</div>
            </div>" : "")}
        </div>

        {(criticalSuggestions.Count > 0 ? $@"
        <div class=""section-header"" style=""margin-top:20px;""><h2>Critical Issues ({criticalSuggestions.Count})</h2></div>
        {string.Join("", criticalSuggestions.Select(s =>
            $@"<div class=""suggestion suggestion-red""><div class=""suggestion-header""><span class=""suggestion-category"">{E(s.Category)}</span><span class=""badge badge-red badge-sm"">RED</span></div><h4>{E(s.Title)}</h4><p class=""suggestion-body"">{E(s.Recommendation)}</p></div>"))}" : "")}

        {(warningSuggestions.Count > 0 ? $@"
        <div class=""section-header"" style=""margin-top:20px;""><h2>Warnings ({warningSuggestions.Count})</h2></div>
        {string.Join("", warningSuggestions.Select(s =>
            $@"<div class=""suggestion suggestion-yellow""><div class=""suggestion-header""><span class=""suggestion-category"">{E(s.Category)}</span><span class=""badge badge-yellow badge-sm"">YELLOW</span></div><h4>{E(s.Title)}</h4><p class=""suggestion-body"">{E(s.Recommendation)}</p></div>"))}" : "")}

        {(criticalSuggestions.Count == 0 && warningSuggestions.Count == 0 ? @"<div class=""empty-state""><div class=""empty-title"">No issues found</div><div class=""empty-sub"">All queries and operations are performing within healthy thresholds.</div></div>" : "")}
    </div>
</div>

<script>
function switchTab(event, tabId) {{
    document.querySelectorAll('.tab-btn').forEach(function(b) {{ b.classList.remove('active'); }});
    document.querySelectorAll('.tab-panel').forEach(function(p) {{ p.classList.remove('active'); }});
    event.currentTarget.classList.add('active');
    document.getElementById(tabId).classList.add('active');
}}
</script>";
    }

    private static string BuildQueryDetailPage(string prefix, Guid reportId, int queryIndex, ProfiledQuery query)
    {
        var qScore = query.OverallScore.ToString().ToLower();

        var suggestions = string.Join("", query.Suggestions.Select(s =>
            $@"<div class=""suggestion suggestion-{s.Severity.ToString().ToLower()}"">
    <div class=""suggestion-header"">
        <span class=""suggestion-category"">{E(s.Category)}</span>
        <span class=""badge badge-{s.Severity.ToString().ToLower()} badge-sm"">{s.Severity}</span>
    </div>
    <h4>{E(s.Title)}</h4>
    <p class=""suggestion-body"">{E(s.Recommendation)}</p>
</div>"));

        var parameters = string.Join("", query.CapturedQuery.Parameters.Select(p =>
            $"<tr><td><code>{E(p.Key)}</code></td><td><code>{E(p.Value?.ToString() ?? "NULL")}</code></td></tr>"));

        var explainSection = "";
        if (query.ExplainResult != null)
        {
            var er = query.ExplainResult;
            var costSection = er.QueryCost.HasValue
                ? $@"<div class=""cost-breakdown"">
    <h3>Cost Breakdown</h3>
    <div class=""cost-grid"">
        <div class=""cost-item""><div class=""cost-val"">{er.QueryCost:F2}</div><div class=""cost-label"">Total Cost</div></div>
        {(er.ReadCost.HasValue ? $"<div class=\"cost-item\"><div class=\"cost-val\">{er.ReadCost:F2}</div><div class=\"cost-label\">Read Cost</div></div>" : "")}
        {(er.EvalCost.HasValue ? $"<div class=\"cost-item\"><div class=\"cost-val\">{er.EvalCost:F2}</div><div class=\"cost-label\">Eval Cost</div></div>" : "")}
        {(er.DataRead != null ? $"<div class=\"cost-item\"><div class=\"cost-val\">{E(er.DataRead)}</div><div class=\"cost-label\">Data Read</div></div>" : "")}
    </div>
</div>"
                : "";

            var analyzeSection = er.ActualRows.HasValue
                ? $@"<div class=""analyze-section"">
    <h3>EXPLAIN ANALYZE — Actual vs Estimated</h3>
    <div class=""analyze-grid"">
        <div class=""analyze-item"">
            <div class=""analyze-label"">Rows Examined (Est.)</div>
            <div class=""analyze-val"">{er.RowsExamined?.ToString("N0") ?? "N/A"}</div>
        </div>
        <div class=""analyze-item"">
            <div class=""analyze-label"">Actual Rows</div>
            <div class=""analyze-val"">{er.ActualRows:N0}</div>
        </div>
        <div class=""analyze-item"">
            <div class=""analyze-label"">Time to First Row</div>
            <div class=""analyze-val"">{er.ActualTimeFirstRow:F3}ms</div>
        </div>
        <div class=""analyze-item"">
            <div class=""analyze-label"">Time to Last Row</div>
            <div class=""analyze-val"">{er.ActualTimeLastRow:F3}ms</div>
        </div>
    </div>
</div>"
                : "";

            explainSection = $@"
<div class=""section-header""><h2>EXPLAIN Analysis</h2></div>
<div class=""explain-card"">
    <table class=""detail-table"">
        <tr><th>Access Type</th><td><code>{er.AccessType ?? "N/A"}</code></td></tr>
        <tr><th>Table</th><td><code>{er.Table ?? "N/A"}</code></td></tr>
        <tr><th>Key Used</th><td><code>{er.KeyUsed ?? "none"}</code></td></tr>
        <tr><th>Possible Keys</th><td><code>{er.PossibleKeys ?? "none"}</code></td></tr>
        <tr><th>Rows Examined</th><td>{er.RowsExamined?.ToString("N0") ?? "N/A"}</td></tr>
        <tr><th>Rows Produced</th><td>{er.RowsProduced?.ToString("N0") ?? "N/A"}</td></tr>
        <tr><th>Filtered</th><td>{er.Filtered?.ToString("F1") ?? "N/A"}%</td></tr>
        <tr><th>Full Table Scan</th><td>{(er.IsFullTableScan ? "<span class='c-red'>Yes</span>" : "<span class='c-green'>No</span>")}</td></tr>
        <tr><th>Uses Filesort</th><td>{(er.UsesFilesort ? "<span class='c-yellow'>Yes</span>" : "No")}</td></tr>
        <tr><th>Uses Temp Table</th><td>{(er.UsesTemporaryTable ? "<span class='c-yellow'>Yes</span>" : "No")}</td></tr>
    </table>

    {costSection}
    {analyzeSection}

    {(er.NestedTables.Count > 0 ? BuildNestedTablesHtml(er.NestedTables) : "")}

    <details class=""raw-json-details"">
        <summary>Raw EXPLAIN JSON</summary>
        <pre class=""json"">{E(er.RawJson)}</pre>
    </details>
</div>";
        }
        else
        {
            explainSection = @"<div class=""section-header""><h2>EXPLAIN Analysis</h2></div><div class=""empty-state""><div class=""empty-sub"">EXPLAIN not available (non-SELECT query or analysis failed).</div></div>";
        }

        return $@"
<a href=""{prefix}/result/{reportId}"" class=""btn-back"" style=""margin-bottom:20px;display:inline-block;"">← Back to Result</a>

<div class=""section-header"">
    <h2>Query Detail</h2>
</div>

<div class=""query-detail-header"">
    <span class=""badge badge-{qScore}"">{query.OverallScore}</span>
    <span class=""query-time"">{query.Metrics.ExecutionTime.TotalMilliseconds:F2}ms</span>
    <span class=""query-rows"">Rows returned: {query.Metrics.RowsReturned}</span>
</div>

<div class=""section-header""><h2>SQL</h2></div>
<pre class=""sql"">{E(query.CapturedQuery.Sql)}</pre>

{(query.CapturedQuery.Parameters.Count > 0 ? $@"
<div class=""section-header""><h2>Parameters</h2></div>
<table class=""detail-table""><thead><tr><th>Name</th><th>Value</th></tr></thead><tbody>{parameters}</tbody></table>" : "")}

{explainSection}

{(query.Suggestions.Count > 0 ? $@"
<div class=""section-header""><h2>Suggestions ({query.Suggestions.Count})</h2></div>
{suggestions}" : "")}

{(query.NplusOneGroup != null ? $@"
<div class=""section-header""><h2>N+1 Detection</h2></div>
<div class=""alert alert-warning"">This query is part of an N+1 pattern with {query.NplusOneGroup.Occurrences} occurrences.</div>
<pre class=""sql"">{E(query.NplusOneGroup.NormalizedSql)}</pre>" : "")}";
    }

    private static string BuildNestedTablesHtml(List<ExplainResult> tables)
    {
        var rows = string.Join("", tables.Select(t => $@"
<tr>
    <td><code>{t.Table ?? "N/A"}</code></td>
    <td><code>{t.AccessType ?? "N/A"}</code></td>
    <td><code>{t.KeyUsed ?? "none"}</code></td>
    <td>{t.RowsExamined?.ToString("N0") ?? "N/A"}</td>
    <td>{(t.QueryCost.HasValue ? t.QueryCost.Value.ToString("F1") : "N/A")}</td>
    <td>{(t.IsFullTableScan ? "<span class='c-red'>Yes</span>" : "No")}</td>
</tr>"));

        return $@"
<h3 style=""margin-top:16px;"">Join Tables</h3>
<table class=""detail-table"">
    <thead><tr><th>Table</th><th>Access</th><th>Key</th><th>Rows</th><th>Cost</th><th>Full Scan</th></tr></thead>
    <tbody>{rows}</tbody>
</table>";
    }

    #endregion

    #region Helpers

    private static string E(string? s) => System.Net.WebUtility.HtmlEncode(s ?? string.Empty);

    private static string TruncateSql(string sql, int maxLen)
    {
        if (sql.Length <= maxLen) return sql;
        return sql[..maxLen] + "...";
    }

    private class ProfileRequest
    {
        public string HandlerFullTypeName { get; set; } = string.Empty;
        public Dictionary<string, string>? Parameters { get; set; }
    }

    private class ArmRequest
    {
        public string HandlerFullTypeName { get; set; } = string.Empty;
    }

    #endregion

    #region Templates

    private const string LayoutTemplate = @"<!DOCTYPE html>
<html lang=""en"">
<head>
    <meta charset=""utf-8"" />
    <meta name=""viewport"" content=""width=device-width, initial-scale=1"" />
    <title>{{TITLE}} — Query Profiler</title>
    <style>
        :root {
            --bg-primary: #0f1117;
            --bg-secondary: #161a23;
            --bg-card: #1c2030;
            --bg-card-hover: #232840;
            --bg-input: #1a1e2e;
            --border: #2a2f42;
            --border-focus: #6c5ce7;
            --text-primary: #e4e6f0;
            --text-secondary: #8b8fa8;
            --text-muted: #5e6280;
            --accent: #6c5ce7;
            --accent-glow: rgba(108,92,231,0.25);
            --green: #00e676;
            --green-bg: rgba(0,230,118,0.1);
            --yellow: #ffc107;
            --yellow-bg: rgba(255,193,7,0.1);
            --red: #ff3d57;
            --red-bg: rgba(255,61,87,0.1);
            --blue: #448aff;
            --blue-bg: rgba(68,138,255,0.1);
            --font: 'Segoe UI', system-ui, -apple-system, sans-serif;
            --mono: 'JetBrains Mono', 'Fira Code', Consolas, monospace;
            --radius: 10px;
            --radius-sm: 6px;
        }
        * { margin:0; padding:0; box-sizing:border-box; }
        body { font-family:var(--font); background:var(--bg-primary); color:var(--text-primary); min-height:100vh; }
        ::-webkit-scrollbar { width:6px; }
        ::-webkit-scrollbar-thumb { background:var(--border); border-radius:3px; }

        /* Topbar */
        .topbar {
            display:flex; align-items:center; justify-content:space-between;
            padding:14px 32px; background:var(--bg-secondary);
            border-bottom:1px solid var(--border); position:sticky; top:0; z-index:100;
        }
        .topbar-left { display:flex; align-items:center; gap:14px; }
        .topbar-logo {
            width:36px; height:36px; border-radius:8px;
            background:linear-gradient(135deg,var(--accent),#a855f7);
            display:flex; align-items:center; justify-content:center;
            font-weight:800; font-size:14px; color:#fff;
        }
        .topbar-title { font-size:16px; font-weight:700; }
        .topbar-sub { font-size:11px; color:var(--text-muted); }
        .topbar-right { display:flex; gap:10px; align-items:center; }

        .container { max-width:1200px; margin:0 auto; padding:24px 32px 48px; }

        /* Stats Row */
        .stats-row { display:grid; grid-template-columns:repeat(4,1fr); gap:14px; margin-bottom:24px; }
        .stat-card {
            background:var(--bg-card); border:1px solid var(--border);
            border-radius:var(--radius); padding:16px 18px; transition:border-color 0.2s;
        }
        .stat-card:hover { border-color:var(--accent); }
        .stat-label { font-size:11px; color:var(--text-muted); text-transform:uppercase; letter-spacing:0.8px; margin-bottom:6px; }
        .stat-value { font-size:26px; font-weight:800; }
        .stat-unit { font-size:14px; font-weight:400; color:var(--text-secondary); }
        .stat-sub { font-size:11px; color:var(--text-secondary); margin-top:4px; }

        .c-green { color:var(--green); }
        .c-yellow { color:var(--yellow); }
        .c-red { color:var(--red); }
        .c-accent { color:var(--accent); }

        /* Section */
        .section-header { margin-bottom:14px; }
        .section-header h2 { font-size:16px; font-weight:700; }
        .section-sub { font-size:12px; color:var(--text-muted); margin-top:4px; }

        /* Buttons */
        .btn {
            padding:8px 18px; border-radius:var(--radius-sm);
            border:1px solid var(--border); background:var(--bg-card);
            color:var(--text-primary); font-size:13px; font-weight:600;
            cursor:pointer; transition:all 0.15s; display:inline-flex;
            align-items:center; gap:6px; text-decoration:none;
        }
        .btn:hover { border-color:var(--accent); background:var(--bg-card-hover); }
        .btn-primary { background:var(--accent); border-color:var(--accent); color:#fff; }
        .btn-primary:hover { background:#5a4bd6; }
        .btn-sm { padding:5px 12px; font-size:11px; }
        .btn-cancel { border-color:var(--red); color:var(--red); }
        .btn-cancel:hover { background:var(--red-bg); }
        .btn-back {
            padding:6px 14px; border-radius:var(--radius-sm);
            border:1px solid var(--border); background:var(--bg-card);
            color:var(--text-primary); font-size:12px; cursor:pointer;
            text-decoration:none; transition:all 0.15s;
        }
        .btn-back:hover { border-color:var(--accent); }

        /* Handler Grid */
        .handler-grid { display:grid; grid-template-columns:repeat(auto-fill, minmax(360px, 1fr)); gap:14px; }
        .handler-card {
            background:var(--bg-card); border:1px solid var(--border);
            border-radius:var(--radius); padding:18px; transition:all 0.2s;
        }
        .handler-card:hover { border-color:var(--accent); transform:translateY(-1px); }
        .handler-card-header { margin-bottom:10px; }
        .handler-card-title { font-size:14px; font-weight:700; }
        .handler-card-types { margin-bottom:14px; display:flex; flex-direction:column; gap:6px; }
        .handler-type-row { display:flex; align-items:center; gap:8px; }
        .handler-type-label {
            font-size:10px; font-weight:700; text-transform:uppercase; letter-spacing:0.5px;
            color:var(--text-muted); min-width:58px;
        }
        .handler-type-value {
            font-family:var(--mono); font-size:11px; color:var(--accent);
            word-break:break-all; background:var(--bg-primary);
            padding:3px 8px; border-radius:4px;
        }
        .handler-card-actions { display:flex; align-items:center; gap:8px; flex-wrap:wrap; }

        /* Search Bar */
        .search-container { display:flex; align-items:center; gap:12px; background:var(--bg-card); border:1px solid var(--border); border-radius:var(--radius); padding:10px 16px; margin-bottom:14px; transition:border-color 0.2s; }
        .search-container:focus-within { border-color:var(--accent); box-shadow:0 0 0 3px rgba(108,92,231,0.15); }
        .search-input { flex:1; background:transparent; border:none; color:var(--text-primary); font-size:13px; outline:none; font-family:var(--font); }
        .search-input::placeholder { color:var(--text-muted); }
        .search-count { font-size:11px; color:var(--text-muted); white-space:nowrap; padding:3px 10px; background:var(--bg-primary); border-radius:20px; }
        .handler-card.hidden-by-search { display:none; }

        /* Badge */
        .badge {
            display:inline-block; padding:3px 10px; border-radius:20px;
            font-size:11px; font-weight:700; text-transform:uppercase;
        }
        .badge-green { background:var(--green-bg); color:var(--green); }
        .badge-yellow { background:var(--yellow-bg); color:var(--yellow); }
        .badge-red { background:var(--red-bg); color:var(--red); }
        .badge-blue { background:var(--blue-bg); color:var(--blue); }

        /* Results List */
        .results-list { display:flex; flex-direction:column; gap:6px; }
        .result-row {
            display:flex; justify-content:space-between; align-items:center;
            background:var(--bg-card); border:1px solid var(--border);
            border-radius:var(--radius-sm); padding:12px 16px; cursor:pointer;
            transition:all 0.15s;
        }
        .result-row:hover { border-color:var(--accent); background:var(--bg-card-hover); }
        .result-row-main { display:flex; align-items:center; gap:10px; }
        .score-dot { width:10px; height:10px; border-radius:50%; flex-shrink:0; }
        .score-dot-green { background:var(--green); }
        .score-dot-yellow { background:var(--yellow); }
        .score-dot-red { background:var(--red); }
        .result-handler-name { font-size:13px; font-weight:600; }
        .result-meta { font-size:11px; color:var(--text-muted); }
        .result-row-stats { display:flex; gap:12px; align-items:center; }
        .result-stat { font-size:12px; color:var(--text-secondary); }

        /* Score Row */
        .score-row {
            display:flex; align-items:center; gap:20px; padding:16px 20px;
            background:var(--bg-card); border:1px solid var(--border);
            border-radius:var(--radius); margin-bottom:24px;
        }
        .score-card { display:flex; align-items:center; gap:10px; }
        .score-badge { font-size:14px; padding:6px 16px; }
        .score-label { font-size:13px; color:var(--text-secondary); }
        .score-detail { display:flex; gap:16px; }
        .score-count { font-size:13px; font-weight:600; }

        /* Query Card */
        .query-card {
            background:var(--bg-card); border:1px solid var(--border);
            border-radius:var(--radius); padding:16px; margin-bottom:12px;
            border-left:4px solid var(--border);
        }
        .query-card-green { border-left-color:var(--green); }
        .query-card-yellow { border-left-color:var(--yellow); }
        .query-card-red { border-left-color:var(--red); }
        .query-card-header { display:flex; justify-content:space-between; align-items:center; margin-bottom:10px; }
        .query-card-left { display:flex; align-items:center; gap:10px; }
        .query-time { font-size:13px; color:var(--text-secondary); font-family:var(--mono); }
        .query-rows { font-size:12px; color:var(--text-muted); }

        .explain-summary { font-size:12px; color:var(--text-secondary); margin:8px 0; line-height:1.6; }

        /* Suggestions */
        .suggestions { margin-top:10px; }
        .suggestion {
            padding:8px 12px; border-radius:var(--radius-sm);
            margin-bottom:6px; font-size:12px; line-height:1.5;
        }
        .suggestion-yellow { background:var(--yellow-bg); border-left:3px solid var(--yellow); }
        .suggestion-red { background:var(--red-bg); border-left:3px solid var(--red); }
        .suggestion-green { background:var(--green-bg); border-left:3px solid var(--green); }
        .suggestion h4 { font-size:13px; margin-bottom:4px; }
        .suggestion-header { display:flex; align-items:center; justify-content:space-between; margin-bottom:6px; }
        .suggestion-category { font-size:10px; font-weight:700; text-transform:uppercase; letter-spacing:0.5px; color:var(--text-muted); }
        .suggestion-body { font-size:12px; line-height:1.7; color:var(--text-secondary); }
        .badge-sm { font-size:9px; padding:2px 6px; }
        .suggestion-category-inline { font-size:9px; font-weight:700; text-transform:uppercase; letter-spacing:0.5px; color:var(--text-muted); margin-right:6px; padding:1px 6px; background:var(--bg-primary); border-radius:3px; display:inline-block; }

        /* N+1 */
        .nplusone-card {
            background:var(--bg-card); border:1px solid var(--red); border-left:4px solid var(--red);
            border-radius:var(--radius); padding:16px; margin-bottom:12px;
        }
        .nplusone-header { display:flex; align-items:center; gap:10px; margin-bottom:8px; }

        /* HTTP Calls */
        .http-call-card {
            background:var(--bg-card); border:1px solid var(--border); border-left:4px solid var(--border);
            border-radius:var(--radius); padding:14px 16px; margin-bottom:10px;
        }
        .http-call-green { border-left-color:var(--green); }
        .http-call-blue { border-left-color:var(--blue); }
        .http-call-red { border-left-color:var(--red); }
        .http-call-header { display:flex; align-items:center; gap:10px; margin-bottom:6px; flex-wrap:wrap; }
        .http-method {
            font-size:11px; font-weight:700; padding:2px 8px; border-radius:4px;
            background:var(--blue-bg); color:var(--blue);
        }
        .http-url { font-size:12px; color:var(--text-secondary); word-break:break-all; flex:1; min-width:0; }
        .http-call-stats { display:flex; gap:16px; }
        .http-stat { font-size:12px; color:var(--text-secondary); font-family:var(--mono); }
        .c-blue { color:var(--blue); }

        /* Memory */
        .memory-card {
            background:var(--bg-card); border:1px solid var(--border);
            border-radius:var(--radius); padding:18px; margin-bottom:24px;
        }
        .memory-grid { display:grid; grid-template-columns:repeat(4,1fr); gap:16px; }
        .memory-stat { text-align:center; }
        .memory-stat-val { font-size:22px; font-weight:800; }
        .memory-stat-label { font-size:10px; color:var(--text-muted); text-transform:uppercase; letter-spacing:0.5px; margin-top:4px; }

        /* EXPLAIN detail */
        .explain-card {
            background:var(--bg-card); border:1px solid var(--border);
            border-radius:var(--radius); padding:18px; margin-bottom:24px;
        }
        .detail-table { width:100%; border-collapse:collapse; margin-bottom:16px; }
        .detail-table th, .detail-table td { padding:8px 12px; text-align:left; border-bottom:1px solid var(--border); font-size:13px; }
        .detail-table th { color:var(--text-muted); font-weight:600; font-size:11px; text-transform:uppercase; letter-spacing:0.5px; width:180px; }

        /* Cost Breakdown */
        .cost-breakdown { margin-top:16px; padding-top:16px; border-top:1px solid var(--border); }
        .cost-breakdown h3 { font-size:14px; margin-bottom:12px; }
        .cost-grid { display:grid; grid-template-columns:repeat(4,1fr); gap:12px; }
        .cost-item { text-align:center; }
        .cost-val { font-size:18px; font-weight:800; color:var(--accent); }
        .cost-label { font-size:10px; color:var(--text-muted); text-transform:uppercase; margin-top:4px; }

        /* Analyze Section */
        .analyze-section { margin-top:16px; padding-top:16px; border-top:1px solid var(--border); }
        .analyze-section h3 { font-size:14px; margin-bottom:12px; }
        .analyze-grid { display:grid; grid-template-columns:repeat(4,1fr); gap:12px; }
        .analyze-item { text-align:center; background:var(--bg-primary); padding:12px; border-radius:var(--radius-sm); }
        .analyze-label { font-size:10px; color:var(--text-muted); text-transform:uppercase; margin-bottom:4px; }
        .analyze-val { font-size:16px; font-weight:700; }

        /* Profile Form */
        .profile-form-card {
            background:var(--bg-card); border:1px solid var(--border);
            border-radius:var(--radius); padding:24px; max-width:600px;
        }

        /* Code blocks */
        pre.sql, pre.json {
            background:var(--bg-primary); border:1px solid var(--border);
            border-radius:var(--radius-sm); padding:14px; overflow-x:auto;
            font-family:var(--mono); font-size:12px; line-height:1.6;
            white-space:pre-wrap; word-break:break-word; margin-bottom:12px;
        }
        code { font-family:var(--mono); background:var(--bg-primary); padding:1px 5px; border-radius:3px; font-size:12px; }

        /* Forms */
        .form-group { margin-bottom:14px; }
        .form-label {
            display:block; font-size:12px; font-weight:600;
            color:var(--text-secondary); margin-bottom:6px; text-transform:uppercase;
            letter-spacing:0.5px;
        }
        .form-input {
            width:100%; padding:10px 14px; border-radius:var(--radius-sm);
            border:1px solid var(--border); background:var(--bg-input);
            color:var(--text-primary); font-size:13px; outline:none;
            transition:border-color 0.15s;
        }
        .form-input:focus { border-color:var(--accent); }

        /* Alert */
        .alert { padding:10px 14px; border-radius:var(--radius-sm); margin-bottom:14px; font-size:13px; }
        .alert-error { background:var(--red-bg); border:1px solid rgba(255,61,87,0.3); color:var(--red); }
        .alert-warning { background:var(--yellow-bg); border:1px solid rgba(255,193,7,0.3); color:var(--yellow); }

        /* Empty State */
        .empty-state {
            text-align:center; padding:40px 20px;
            background:var(--bg-card); border:1px dashed var(--border);
            border-radius:var(--radius);
        }
        .empty-title { font-size:16px; font-weight:700; margin-bottom:6px; }
        .empty-sub { font-size:13px; color:var(--text-muted); }

        /* Raw JSON details */
        .raw-json-details { margin-top:16px; }
        .raw-json-details summary {
            cursor:pointer; font-size:13px; color:var(--text-secondary);
            padding:8px 0; user-select:none;
        }
        .raw-json-details summary:hover { color:var(--accent); }

        /* Query Detail Header */
        .query-detail-header {
            display:flex; align-items:center; gap:12px;
            margin-bottom:20px; padding:14px 18px;
            background:var(--bg-card); border:1px solid var(--border);
            border-radius:var(--radius);
        }

        /* Spinner */
        .spinner {
            display:inline-block; width:14px; height:14px;
            border:2px solid var(--text-muted); border-top-color:var(--accent);
            border-radius:50%; animation:spin 0.8s linear infinite;
            vertical-align:middle;
        }
        @keyframes spin { to { transform:rotate(360deg); } }
        .arm-status { display:inline-flex; align-items:center; gap:8px; font-size:12px; color:var(--text-secondary); }

        /* Tabs */
        .tabs-container { margin-bottom:24px; }
        .tab-bar { display:flex; gap:0; border-bottom:2px solid var(--border); margin-bottom:20px; overflow-x:auto; }
        .tab-btn {
            padding:12px 20px; background:none; border:none; color:var(--text-muted); font-size:13px; font-weight:600;
            cursor:pointer; border-bottom:2px solid transparent; margin-bottom:-2px; transition:all 0.2s;
            white-space:nowrap; display:flex; align-items:center; gap:8px; font-family:var(--font);
        }
        .tab-btn:hover { color:var(--text-primary); background:var(--bg-card); }
        .tab-btn.active { color:var(--accent); border-bottom-color:var(--accent); }
        .tab-btn .tab-badge {
            font-size:10px; padding:2px 7px; border-radius:10px; font-weight:700;
            background:var(--bg-secondary); color:var(--text-muted);
        }
        .tab-btn.active .tab-badge { background:var(--accent-glow); color:var(--accent); }
        .tab-badge-red { background:var(--red-bg) !important; color:var(--red) !important; }
        .tab-badge-yellow { background:var(--yellow-bg) !important; color:var(--yellow) !important; }
        .tab-badge-green { background:var(--green-bg) !important; color:var(--green) !important; }
        .tab-panel { display:none; }
        .tab-panel.active { display:block; }

        /* Insight Cards */
        .insight-grid { display:grid; grid-template-columns:repeat(2,1fr); gap:14px; margin-bottom:20px; }
        .insight-card {
            background:var(--bg-card); border:1px solid var(--border); border-radius:var(--radius);
            padding:18px; border-left:4px solid var(--border);
        }
        .insight-card-green { border-left-color:var(--green); }
        .insight-card-yellow { border-left-color:var(--yellow); }
        .insight-card-red { border-left-color:var(--red); }
        .insight-card-blue { border-left-color:var(--blue); }
        .insight-header { display:flex; align-items:center; justify-content:space-between; margin-bottom:10px; }
        .insight-title { font-size:13px; font-weight:700; }
        .insight-value { font-size:24px; font-weight:800; margin-bottom:4px; }
        .insight-sub { font-size:11px; color:var(--text-muted); line-height:1.5; }
        .insight-eval { display:inline-block; font-size:10px; font-weight:700; text-transform:uppercase; padding:3px 8px; border-radius:4px; letter-spacing:0.5px; }
        .eval-good { background:var(--green-bg); color:var(--green); }
        .eval-warning { background:var(--yellow-bg); color:var(--yellow); }
        .eval-critical { background:var(--red-bg); color:var(--red); }
        .eval-info { background:var(--blue-bg); color:var(--blue); }

        /* Timeline */
        .timeline-bar { display:flex; height:28px; border-radius:var(--radius-sm); overflow:hidden; margin-bottom:16px; background:var(--bg-secondary); }
        .timeline-segment { display:flex; align-items:center; justify-content:center; font-size:9px; font-weight:700; color:#fff; min-width:2px; transition:all 0.3s; }
        .timeline-legend { display:flex; gap:16px; flex-wrap:wrap; margin-bottom:20px; }
        .timeline-legend-item { display:flex; align-items:center; gap:6px; font-size:11px; color:var(--text-secondary); }
        .timeline-dot { width:8px; height:8px; border-radius:50%; }

        /* Toast */
        .toast-container { position:fixed; bottom:24px; right:24px; z-index:300; display:flex; flex-direction:column; gap:8px; }
        .toast {
            padding:12px 20px; border-radius:var(--radius-sm);
            background:var(--bg-card); border:1px solid var(--border);
            font-size:13px; min-width:280px; box-shadow:0 4px 16px rgba(0,0,0,0.4);
            animation:toastIn 0.3s ease; display:flex; align-items:center; gap:8px;
        }
        @keyframes toastIn { from { opacity:0; transform:translateY(10px); } to { opacity:1; transform:none; } }
        .toast-success { border-color:var(--green); }
        .toast-error { border-color:var(--red); }
        .toast-icon { font-size:16px; }

        @media (max-width:768px) {
            .stats-row { grid-template-columns:repeat(2,1fr); }
            .handler-grid { grid-template-columns:1fr; }
            .container { padding:16px; }
            .memory-grid { grid-template-columns:repeat(2,1fr); }
            .cost-grid { grid-template-columns:repeat(2,1fr); }
            .analyze-grid { grid-template-columns:repeat(2,1fr); }
        }
    </style>
</head>
<body>
    <div class=""topbar"">
        <div class=""topbar-left"">
            <div class=""topbar-logo"">QP</div>
            <div>
                <div class=""topbar-title"">MySQL Query Profiler</div>
                <div class=""topbar-sub"">Performance Analysis & Database Health</div>
            </div>
        </div>
        <div class=""topbar-right"">
            <a href=""{{PREFIX}}/dashboard"" class=""btn btn-sm"">Dashboard</a>
            <a href=""{{PREFIX}}/logout"" class=""btn btn-sm"">Logout</a>
        </div>
    </div>
    <div class=""container"">
        {{BODY}}
    </div>
</body>
</html>";

    private const string LoginLayoutTemplate = @"<!DOCTYPE html>
<html lang=""en"">
<head>
    <meta charset=""utf-8"" />
    <meta name=""viewport"" content=""width=device-width, initial-scale=1"" />
    <title>{{TITLE}} — Query Profiler</title>
    <style>
        :root {
            --bg-primary: #0f1117;
            --bg-secondary: #161a23;
            --bg-card: #1c2030;
            --bg-input: #1a1e2e;
            --border: #2a2f42;
            --text-primary: #e4e6f0;
            --text-secondary: #8b8fa8;
            --text-muted: #5e6280;
            --accent: #6c5ce7;
            --red: #ff3d57;
            --red-bg: rgba(255,61,87,0.1);
            --font: 'Segoe UI', system-ui, -apple-system, sans-serif;
            --radius: 10px;
            --radius-sm: 6px;
        }
        * { margin:0; padding:0; box-sizing:border-box; }
        body { font-family:var(--font); background:var(--bg-primary); color:var(--text-primary); min-height:100vh; }

        .login-container { display:flex; align-items:center; justify-content:center; min-height:100vh; }
        .login-card {
            background:var(--bg-secondary); border:1px solid var(--border);
            border-radius:12px; padding:40px; width:100%; max-width:400px; text-align:center;
        }
        .login-logo {
            width:56px; height:56px; border-radius:12px; margin:0 auto 20px;
            background:linear-gradient(135deg,var(--accent),#a855f7);
            display:flex; align-items:center; justify-content:center;
            font-weight:800; font-size:20px; color:#fff;
        }
        .login-card h1 { font-size:22px; margin-bottom:8px; }
        .login-sub { font-size:13px; color:var(--text-muted); margin-bottom:24px; }

        .form-group { margin-bottom:14px; text-align:left; }
        .form-label {
            display:block; font-size:12px; font-weight:600;
            color:var(--text-secondary); margin-bottom:6px; text-transform:uppercase;
            letter-spacing:0.5px;
        }
        .form-input {
            width:100%; padding:10px 14px; border-radius:var(--radius-sm);
            border:1px solid var(--border); background:var(--bg-input);
            color:var(--text-primary); font-size:13px; outline:none;
            transition:border-color 0.15s;
        }
        .form-input:focus { border-color:var(--accent); }

        .btn {
            padding:10px 24px; border-radius:var(--radius-sm);
            border:1px solid var(--accent); background:var(--accent);
            color:#fff; font-size:14px; font-weight:600; cursor:pointer;
            transition:all 0.15s;
        }
        .btn:hover { background:#5a4bd6; }
        .btn-primary { background:var(--accent); border-color:var(--accent); color:#fff; }

        .alert { padding:10px 14px; border-radius:var(--radius-sm); margin-bottom:14px; font-size:13px; }
        .alert-error { background:var(--red-bg); border:1px solid rgba(255,61,87,0.3); color:var(--red); }
    </style>
</head>
<body>
    {{BODY}}
</body>
</html>";

    #endregion
}
