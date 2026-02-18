using System.Collections.Concurrent;
using MysqlQueryProfiler.MediatR;

namespace MysqlQueryProfiler.Profiling;

public enum ArmingStatus
{
    Pending = 0,
    Capturing = 1,
    Completed = 2,
    Failed = 3,
    Disarmed = 4
}

public class ArmingEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required HandlerInfo HandlerInfo { get; init; }
    public required Type RequestType { get; init; }
    public DateTime ArmedAt { get; init; } = DateTime.UtcNow;

    private int _status;
    public ArmingStatus Status => (ArmingStatus)_status;

    public Guid? ReportId { get; private set; }
    public string? ErrorMessage { get; private set; }

    public bool TryClaimCapture()
    {
        return Interlocked.CompareExchange(ref _status, 1, 0) == 0;
    }

    public void MarkCompleted(Guid reportId)
    {
        ReportId = reportId;
        Interlocked.Exchange(ref _status, 2);
    }

    public void MarkFailed(string error)
    {
        ErrorMessage = error;
        Interlocked.Exchange(ref _status, 3);
    }

    public void MarkDisarmed()
    {
        Interlocked.CompareExchange(ref _status, 4, 0);
    }
}

public interface IProfilingArmingService
{
    ArmingEntry Arm(HandlerInfo handlerInfo);
    ArmingEntry? TryClaim(Type requestType);
    void Complete(Guid armingId, Guid reportId);
    void Fail(Guid armingId, string errorMessage);
    void Disarm(Guid armingId);
    ArmingEntry? GetStatus(Guid armingId);
    IReadOnlyList<ArmingEntry> GetActive();
}

public class ProfilingArmingService : IProfilingArmingService
{
    private readonly ConcurrentDictionary<string, ArmingEntry> _armed = new();
    private readonly ConcurrentDictionary<Guid, ArmingEntry> _entries = new();

    public ArmingEntry Arm(HandlerInfo handlerInfo)
    {
        var entry = new ArmingEntry
        {
            HandlerInfo = handlerInfo,
            RequestType = handlerInfo.RequestType
        };

        var key = handlerInfo.RequestType.FullName!;

        if (_armed.TryRemove(key, out var existing))
        {
            existing.MarkDisarmed();
        }

        _armed[key] = entry;
        _entries[entry.Id] = entry;

        return entry;
    }

    public ArmingEntry? TryClaim(Type requestType)
    {
        var key = requestType.FullName!;

        if (!_armed.TryGetValue(key, out var entry))
            return null;

        if (!entry.TryClaimCapture())
            return null;

        _armed.TryRemove(key, out _);

        return entry;
    }

    public void Complete(Guid armingId, Guid reportId)
    {
        if (_entries.TryGetValue(armingId, out var entry))
        {
            entry.MarkCompleted(reportId);
        }
    }

    public void Fail(Guid armingId, string errorMessage)
    {
        if (_entries.TryGetValue(armingId, out var entry))
        {
            entry.MarkFailed(errorMessage);
        }
    }

    public void Disarm(Guid armingId)
    {
        if (_entries.TryGetValue(armingId, out var entry))
        {
            entry.MarkDisarmed();
            var key = entry.RequestType.FullName!;
            _armed.TryRemove(key, out _);
        }
    }

    public ArmingEntry? GetStatus(Guid armingId)
    {
        _entries.TryGetValue(armingId, out var entry);
        return entry;
    }

    public IReadOnlyList<ArmingEntry> GetActive()
    {
        return _entries.Values
            .Where(e => e.Status is ArmingStatus.Pending or ArmingStatus.Capturing)
            .OrderByDescending(e => e.ArmedAt)
            .ToList();
    }
}
