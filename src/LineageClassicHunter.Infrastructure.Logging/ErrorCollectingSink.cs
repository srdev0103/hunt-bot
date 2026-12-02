using LineageClassicHunter.Abstractions.Monitoring;
using Serilog.Core;
using Serilog.Events;

namespace LineageClassicHunter.Infrastructure.Logging;

/// <summary>
/// Module 10 Error Logger: a Serilog sink (restricted to Warning and above) that counts every warning and error the
/// application logs, per level and per source, and keeps the most recent entries. Thread-safe.
/// </summary>
public sealed class ErrorCollectingSink : ILogEventSink, IErrorLog
{
    private readonly Queue<ErrorEntry> _recent;
    private readonly Dictionary<string, int> _bySource = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private int _warnings;
    private int _errors;
    private int _fatal;
    private DateTimeOffset? _firstAt;
    private DateTimeOffset? _lastAt;

    public ErrorCollectingSink(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        _recent = new Queue<ErrorEntry>(capacity);
    }

    /// <summary>Number of recent entries kept.</summary>
    public int Capacity { get; }

    public event EventHandler? Changed;

    public ErrorLogSnapshot Current
    {
        get
        {
            lock (_lock)
            {
                return new ErrorLogSnapshot(
                    _warnings,
                    _errors,
                    _fatal,
                    new Dictionary<string, int>(_bySource, StringComparer.Ordinal),
                    [.. _recent],
                    _firstAt,
                    _lastAt);
            }
        }
    }

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        if (logEvent.Level < LogEventLevel.Warning)
        {
            return; // Defensive: the pipeline restricts this sink to Warning and above.
        }

        var entry = new ErrorEntry(
            logEvent.Timestamp,
            LogEventFormatting.MapLevel(logEvent.Level),
            LogEventFormatting.Source(logEvent),
            LogEventFormatting.Message(logEvent),
            logEvent.Exception?.GetType().Name,
            logEvent.Exception?.Message);

        lock (_lock)
        {
            switch (logEvent.Level)
            {
                case LogEventLevel.Warning:
                    _warnings++;
                    break;
                case LogEventLevel.Error:
                    _errors++;
                    break;
                default:
                    _fatal++;
                    break;
            }

            _bySource[entry.Source] = _bySource.GetValueOrDefault(entry.Source) + 1;
            _firstAt ??= entry.Timestamp;
            _lastAt = entry.Timestamp;
            if (_recent.Count == Capacity)
            {
                _recent.Dequeue();
            }

            _recent.Enqueue(entry);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        lock (_lock)
        {
            _warnings = _errors = _fatal = 0;
            _bySource.Clear();
            _recent.Clear();
            _firstAt = _lastAt = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
