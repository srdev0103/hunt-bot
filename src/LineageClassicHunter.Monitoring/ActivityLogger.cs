using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Monitoring.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Monitoring;

/// <summary>
/// Default <see cref="IActivityLogger"/>: writes each record to the application log (category
/// <see cref="LogCategory"/>, so the activity feed shows the source "Activity") with its kind and target as structured
/// properties, and keeps the most recent records for statistics.
/// </summary>
internal sealed partial class ActivityLogger : IActivityLogger
{
    public const string LogCategory = "LineageClassicHunter.Activity";

    private readonly ILogger _logger;
    private readonly ILogger<ActivityLogger> _diagnostics;
    private readonly Queue<ActivityRecord> _records;
    private readonly Lock _sync = new();

    public ActivityLogger(IOptions<MonitoringSettings> settings, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        Capacity = settings.Value.ActivityCapacity;
        _records = new Queue<ActivityRecord>(Math.Min(Capacity, 1024));
        _logger = loggerFactory.CreateLogger(LogCategory);
        _diagnostics = loggerFactory.CreateLogger<ActivityLogger>();
    }

    public int Capacity { get; }

    public event EventHandler<ActivityRecord>? Recorded;

    public void Record(ActivityRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        lock (_sync)
        {
            if (_records.Count == Capacity)
            {
                _records.Dequeue();
            }

            _records.Enqueue(record);
        }

        using (_logger.BeginScope(new KeyValuePair<string, object?>[]
        {
            new("ActivityKind", record.Kind.ToString()),
            new("TargetTrackId", record.TargetTrackId),
            new("TargetName", record.TargetName),
        }))
        {
            LogActivity(_logger, ToLogLevel(record.Level), record.Message);
        }

        var handlers = Recorded;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<ActivityRecord>>())
        {
            try
            {
                handler(this, record);
            }
            catch (Exception ex)
            {
                LogSubscriberFailed(_diagnostics, ex);
            }
        }
    }

    public IReadOnlyList<ActivityRecord> GetRecent()
    {
        lock (_sync)
        {
            return [.. _records];
        }
    }

    private static LogLevel ToLogLevel(ActivityLevel level) => level switch
    {
        ActivityLevel.Verbose => LogLevel.Trace,
        ActivityLevel.Debug => LogLevel.Debug,
        ActivityLevel.Warning => LogLevel.Warning,
        ActivityLevel.Error => LogLevel.Error,
        ActivityLevel.Fatal => LogLevel.Critical,
        _ => LogLevel.Information,
    };

    [LoggerMessage(Message = "{Message}")]
    private static partial void LogActivity(ILogger logger, LogLevel level, string message);

    [LoggerMessage(Level = LogLevel.Error, Message = "An activity subscriber threw an exception")]
    private static partial void LogSubscriberFailed(ILogger logger, Exception exception);
}
