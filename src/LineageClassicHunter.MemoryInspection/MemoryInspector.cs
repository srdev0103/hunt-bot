using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.MemoryInspection.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection;

/// <summary>
/// Default <see cref="IMemoryInspector"/>. Follows the process selected by <see cref="IProcessMonitor"/>:
/// opens a read session when a game process appears, re-opens when it is replaced (restart or ID reuse),
/// closes when it exits, and reads the configured fields on every refresh.
/// </summary>
internal sealed partial class MemoryInspector : IMemoryInspector, IDisposable
{
    private readonly IProcessMonitor _processMonitor;
    private readonly IProcessMemoryProvider _provider;
    private readonly IMemoryDataReader _reader;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MemoryInspector> _logger;
    private readonly bool _enabled;
    private readonly TimeSpan _openRetryInterval;
    private readonly Lock _sync = new();

    private MemoryInspectionSnapshot _current = MemoryInspectionSnapshot.Initial;
    private IProcessMemory? _session;
    private GameProcessInfo? _sessionProcess;
    private GameProcessInfo? _failedProcess;
    private DateTimeOffset _failedAt;
    private bool _disposed;

    public MemoryInspector(
        IProcessMonitor processMonitor,
        IProcessMemoryProvider provider,
        IMemoryDataReader reader,
        IOptions<MemoryInspectionSettings> settings,
        TimeProvider timeProvider,
        ILogger<MemoryInspector> logger)
    {
        ArgumentNullException.ThrowIfNull(processMonitor);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _processMonitor = processMonitor;
        _provider = provider;
        _reader = reader;
        _timeProvider = timeProvider;
        _logger = logger;
        _enabled = settings.Value.Enabled;
        _openRetryInterval = settings.Value.OpenRetryInterval;
    }

    public MemoryInspectionSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event EventHandler<MemoryInspectionChangedEventArgs>? Changed;

    public MemoryInspectionSnapshot Refresh()
    {
        MemoryInspectionSnapshot previous;
        MemoryInspectionSnapshot next;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _current;
            next = Evaluate(previous);
            _current = next;
        }

        Publish(previous, next);
        return next;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            CloseSession();
        }
    }

    private MemoryInspectionSnapshot Evaluate(MemoryInspectionSnapshot previous)
    {
        if (!_enabled)
        {
            return new MemoryInspectionSnapshot(MemoryInspectionStatus.Disabled, null, ProcessBitness.Unknown, [], "Memory inspection is disabled in configuration.");
        }

        var process = _processMonitor.Current;
        if (process.Status != GameProcessStatus.Running || process.Process is null)
        {
            CloseSession();
            return new MemoryInspectionSnapshot(MemoryInspectionStatus.NoProcess, null, ProcessBitness.Unknown, [], "No game process is selected.");
        }

        var target = process.Process;
        if (_session is not null && (_sessionProcess is null || !_sessionProcess.IsSameProcess(target) || !_session.IsAlive))
        {
            CloseSession(); // Different process instance, or the old one exited.
        }

        if (_session is null)
        {
            if (_failedProcess is not null && _failedProcess.IsSameProcess(target)
                && _timeProvider.GetUtcNow() - _failedAt < _openRetryInterval)
            {
                return previous; // Do not hammer OpenProcess while access is being refused.
            }

            var opened = _provider.Open(target.ProcessId);
            if (opened.Status != MemoryOpenStatus.Opened || opened.Memory is null)
            {
                _failedProcess = target;
                _failedAt = _timeProvider.GetUtcNow();
                return new MemoryInspectionSnapshot(MapStatus(opened.Status), target.ProcessId, target.Bitness, [], opened.Detail);
            }

            _session = opened.Memory;
            _sessionProcess = target;
            _failedProcess = null;
            LogAttached(target.ProcessId, _session.Bitness.ToString());
        }

        try
        {
            var fields = _reader.ReadFields(_session);
            var collections = _reader.ReadCollections(_session);
            var detail = fields.Count == 0 && collections.Count == 0
                ? "No memory fields or collections are configured (MemoryInspection:Fields / Collections)."
                : null;
            return new MemoryInspectionSnapshot(MemoryInspectionStatus.Attached, target.ProcessId, _session.Bitness, fields, detail)
            {
                Collections = collections,
            };
        }
        catch (Exception ex)
        {
            if (previous.Status != MemoryInspectionStatus.Error)
            {
                LogReadFailed(ex);
            }

            CloseSession();
            return new MemoryInspectionSnapshot(MemoryInspectionStatus.Error, target.ProcessId, target.Bitness, [], ex.Message);
        }
    }

    private void CloseSession()
    {
        if (_session is null)
        {
            return;
        }

        var processId = _session.ProcessId;
        _session.Dispose();
        _session = null;
        _sessionProcess = null;
        LogDetached(processId);
    }

    private static MemoryInspectionStatus MapStatus(MemoryOpenStatus status) => status switch
    {
        MemoryOpenStatus.ProcessNotFound => MemoryInspectionStatus.NoProcess,
        MemoryOpenStatus.AccessDenied => MemoryInspectionStatus.AccessDenied,
        MemoryOpenStatus.Unsupported => MemoryInspectionStatus.Unsupported,
        _ => MemoryInspectionStatus.Error,
    };

    private void Publish(MemoryInspectionSnapshot previous, MemoryInspectionSnapshot next)
    {
        if (previous.Equals(next))
        {
            return;
        }

        if (previous.Status != next.Status)
        {
            if (next.Status is MemoryInspectionStatus.AccessDenied or MemoryInspectionStatus.Unsupported or MemoryInspectionStatus.Error)
            {
                LogStatusProblem(previous.Status.ToString(), next.Status.ToString(), next.Detail ?? string.Empty);
            }
            else
            {
                LogStatusChanged(previous.Status.ToString(), next.Status.ToString(), next.Detail ?? $"{next.ValidFieldCount}/{next.Fields.Count} fields valid");
            }
        }
        else if (previous.ValidFieldCount != next.ValidFieldCount)
        {
            LogValidityChanged(next.ValidFieldCount, next.Fields.Count);
        }

        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        var args = new MemoryInspectionChangedEventArgs(previous, next);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<MemoryInspectionChangedEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                LogSubscriberFailed(ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Memory inspection attached to process {ProcessId} ({Bitness})")]
    private partial void LogAttached(int processId, string bitness);

    [LoggerMessage(Level = LogLevel.Information, Message = "Memory inspection detached from process {ProcessId}")]
    private partial void LogDetached(int processId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Memory inspection {Previous} -> {Current}: {Description}")]
    private partial void LogStatusChanged(string previous, string current, string description);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Memory inspection {Previous} -> {Current}: {Description}")]
    private partial void LogStatusProblem(string previous, string current, string description);

    [LoggerMessage(Level = LogLevel.Information, Message = "Memory fields valid: {Valid}/{Total}")]
    private partial void LogValidityChanged(int valid, int total);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading memory fields failed")]
    private partial void LogReadFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A memory inspection subscriber threw an exception")]
    private partial void LogSubscriberFailed(Exception exception);
}
