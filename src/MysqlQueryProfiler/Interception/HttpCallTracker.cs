using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;

namespace MysqlQueryProfiler.Interception;

public class HttpCallTracker : IDisposable
{
    private readonly IProfilingSessionAccessor _sessionAccessor;
    private readonly IDisposable _listenerSubscription;
    private readonly ConcurrentDictionary<HttpRequestMessage, DateTime> _pendingRequests = new();

    public HttpCallTracker(IProfilingSessionAccessor sessionAccessor)
    {
        _sessionAccessor = sessionAccessor;
        _listenerSubscription = DiagnosticListener.AllListeners.Subscribe(new DiagnosticObserver(this));
    }

    internal void OnRequestStart(HttpRequestMessage request)
    {
        if (_sessionAccessor.Current is null || !_sessionAccessor.Current.IsActive)
            return;

        _pendingRequests[request] = DateTime.UtcNow;
    }

    internal void OnRequestEnd(HttpRequestMessage request, HttpResponseMessage? response)
    {
        if (!_pendingRequests.TryRemove(request, out var startedAt))
            return;

        var session = _sessionAccessor.Current;
        if (session is null || !session.IsActive)
            return;

        session.AddHttpCall(new CapturedHttpCall
        {
            Url = request.RequestUri?.ToString() ?? string.Empty,
            Method = request.Method.Method,
            StatusCode = response is not null ? (int)response.StatusCode : null,
            Duration = DateTime.UtcNow - startedAt,
            StartedAt = startedAt
        });
    }

    public void Dispose()
    {
        _listenerSubscription.Dispose();
        _pendingRequests.Clear();
    }

    private class DiagnosticObserver : IObserver<DiagnosticListener>
    {
        private readonly HttpCallTracker _tracker;

        public DiagnosticObserver(HttpCallTracker tracker) => _tracker = tracker;

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "HttpHandlerDiagnosticListener")
            {
                listener.Subscribe(new HttpEventObserver(_tracker));
            }
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }

    private class HttpEventObserver : IObserver<KeyValuePair<string, object?>>
    {
        private readonly HttpCallTracker _tracker;

        public HttpEventObserver(HttpCallTracker tracker) => _tracker = tracker;

        public void OnNext(KeyValuePair<string, object?> kvp)
        {
            switch (kvp.Key)
            {
                case "System.Net.Http.HttpRequestOut.Start":
                    if (GetRequest(kvp.Value) is { } req)
                        _tracker.OnRequestStart(req);
                    break;

                case "System.Net.Http.HttpRequestOut.Stop":
                    if (GetRequest(kvp.Value) is { } reqStop)
                    {
                        var resp = GetResponse(kvp.Value);
                        _tracker.OnRequestEnd(reqStop, resp);
                    }
                    break;
            }
        }

        private static HttpRequestMessage? GetRequest(object? value)
        {
            if (value is null) return null;
            var prop = value.GetType().GetProperty("Request");
            return prop?.GetValue(value) as HttpRequestMessage;
        }

        private static HttpResponseMessage? GetResponse(object? value)
        {
            if (value is null) return null;
            var prop = value.GetType().GetProperty("Response");
            return prop?.GetValue(value) as HttpResponseMessage;
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }
}
