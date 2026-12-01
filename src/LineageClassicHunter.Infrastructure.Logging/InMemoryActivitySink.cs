using System.Globalization;
using LineageClassicHunter.Abstractions.Monitoring;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace LineageClassicHunter.Infrastructure.Logging;

/// <summary>
/// Serilog sink that keeps the most recent log events in a bounded, thread-safe buffer
/// and exposes them as an <see cref="IActivityFeed"/>.
/// </summary>
public sealed class InMemoryActivitySink : ILogEventSink, IActivityFeed
{
    private const string DefaultSource = "Application";

    private static readonly MessageTemplateTextFormatter MessageFormatter = new("{Message:lj}", CultureInfo.InvariantCulture);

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

        var entry = new ActivityEntry(logEvent.Timestamp, MapLevel(logEvent.Level), GetSource(logEvent), RenderMessage(logEvent));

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

    internal static ActivityLevel MapLevel(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => ActivityLevel.Verbose,
        LogEventLevel.Debug => ActivityLevel.Debug,
        LogEventLevel.Information => ActivityLevel.Information,
        LogEventLevel.Warning => ActivityLevel.Warning,
        LogEventLevel.Error => ActivityLevel.Error,
        LogEventLevel.Fatal => ActivityLevel.Fatal,
        _ => ActivityLevel.Information,
    };

    private static string GetSource(LogEvent logEvent)
    {
        if (logEvent.Properties.TryGetValue(Constants.SourceContextPropertyName, out var value)
            && value is ScalarValue { Value: string context }
            && !string.IsNullOrWhiteSpace(context))
        {
            var lastDot = context.LastIndexOf('.');
            return lastDot >= 0 && lastDot < context.Length - 1 ? context[(lastDot + 1)..] : context;
        }

        return DefaultSource;
    }

    private static string RenderMessage(LogEvent logEvent)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        MessageFormatter.Format(logEvent, writer);
        var message = writer.ToString();
        return logEvent.Exception is null ? message : $"{message} ({logEvent.Exception.GetType().Name}: {logEvent.Exception.Message})";
    }
}
