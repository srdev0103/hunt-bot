using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace LineageClassicHunter.Infrastructure.Logging;

/// <summary>Builds the application's Serilog pipeline.</summary>
public static class SerilogLoggerFactory
{
    public const string LogFileNamePattern = "hunter-.log";

    private const string OutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// Creates a logger that writes to a rolling daily file, the debugger output, the activity sink and, when given,
    /// the error sink (warnings and above).
    /// </summary>
    /// <exception cref="IOException">The log directory cannot be created.</exception>
    /// <exception cref="UnauthorizedAccessException">The log directory is not writable.</exception>
    public static Logger Create(LoggingSettings settings, string logDirectory, ILogEventSink activitySink, ILogEventSink? errorSink = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);
        ArgumentNullException.ThrowIfNull(activitySink);

        Directory.CreateDirectory(logDirectory);

        var configuration = new LoggerConfiguration()
            .MinimumLevel.Is(settings.MinimumLevel)
            .Enrich.FromLogContext()
            .WriteTo.Debug(outputTemplate: OutputTemplate, formatProvider: System.Globalization.CultureInfo.InvariantCulture)
            .WriteTo.File(
                path: Path.Combine(logDirectory, LogFileNamePattern),
                outputTemplate: OutputTemplate,
                formatProvider: System.Globalization.CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: settings.RetainedFileCountLimit,
                fileSizeLimitBytes: settings.FileSizeLimitBytes,
                rollOnFileSizeLimit: true)
            .WriteTo.Sink(activitySink, restrictedToMinimumLevel: settings.ActivityFeedMinimumLevel);
        if (errorSink is not null)
        {
            configuration = configuration.WriteTo.Sink(errorSink, restrictedToMinimumLevel: LogEventLevel.Warning);
        }

        return configuration.CreateLogger();
    }
}
