using LineageClassicHunter.Abstractions.Monitoring;
using Serilog.Core;
using Serilog.Events;

namespace LineageClassicHunter.Infrastructure.Logging;

/// <summary>
/// Serilog sink that keeps the most recent log events in a bounded, thread-safe buffer
/// and exposes them as an <see cref="IActivityFeed"/>.
/// </summary>
public sealed class InMemoryActivitySink : ILogEventSink, IActivityFeed
{
    private readonly Queue<ActivityEntry> _entries;
    private readonly Lock _lock = new();

    public InMemoryActivitySink(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        _entries = new Queue<ActivityEntry>(capacity);
    }

    public int Capacity { get; }

    public event EventHandler<ActivityEntry>? EntryAdded;

    public IReadOnlyList<ActivityEntry> GetRecent()
    {
        lock (_lock)
        {
            return [.. _entries];
        }
    }

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        var entry = new ActivityEntry(logEvent.Timestamp, MapLevel(logEvent.Level), LogEventFormatting.Source(logEvent), RenderMessage(logEvent));

        lock (_lock)
        {
            if (_entries.Count == Capacity)
            {
                _entries.Dequeue();
            }

            _entries.Enqueue(entry);
        }

        EntryAdded?.Invoke(this, entry);
    }

    internal static ActivityLevel MapLevel(LogEventLevel level) => LogEventFormatting.MapLevel(level);

    private static string RenderMessage(LogEvent logEvent)
    {
        var message = LogEventFormatting.Message(logEvent);
        return logEvent.Exception is null ? message : $"{message} ({logEvent.Exception.GetType().Name}: {logEvent.Exception.Message})";
    }
}
