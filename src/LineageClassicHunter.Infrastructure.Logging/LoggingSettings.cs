using Microsoft.Extensions.Configuration;
using Serilog.Events;

namespace LineageClassicHunter.Infrastructure.Logging;

/// <summary>
/// Strongly typed logging settings bound from the <c>ApplicationLogging</c> configuration section.
/// </summary>
public sealed class LoggingSettings
{
    public const string SectionName = "ApplicationLogging";

    /// <summary>Minimum level written to the file and debug sinks.</summary>
    public LogEventLevel MinimumLevel { get; set; } = LogEventLevel.Information;

    /// <summary>Minimum level shown in the dashboard activity feed.</summary>
    public LogEventLevel ActivityFeedMinimumLevel { get; set; } = LogEventLevel.Information;

    /// <summary>Number of entries kept in the in-memory activity feed.</summary>
    public int ActivityFeedCapacity { get; set; } = 200;

    /// <summary>Number of recent warnings/errors kept by the error log (Module 10 Error Logger).</summary>
    public int ErrorLogCapacity { get; set; } = 100;

    /// <summary>Log directory. Empty means <c>%LOCALAPPDATA%\LineageClassicHunter\logs</c>.</summary>
    public string? LogDirectory { get; set; }

    /// <summary>Number of daily log files retained.</summary>
    public int RetainedFileCountLimit { get; set; } = 14;

    /// <summary>Maximum size of a single log file before rolling.</summary>
    public long FileSizeLimitBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>Binds and validates settings from configuration.</summary>
    /// <exception cref="InvalidOperationException">The settings are invalid.</exception>
    public static LoggingSettings Load(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var settings = configuration.GetSection(SectionName).Get<LoggingSettings>() ?? new LoggingSettings();
        var errors = settings.Validate();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("Invalid logging configuration: " + string.Join(" ", errors));
        }

        return settings;
    }

    /// <summary>Returns validation errors; empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (ActivityFeedCapacity is < 1 or > 10_000)
        {
            errors.Add($"{SectionName}:{nameof(ActivityFeedCapacity)} must be between 1 and 10000.");
        }

        if (ErrorLogCapacity is < 1 or > 10_000)
        {
            errors.Add($"{SectionName}:{nameof(ErrorLogCapacity)} must be between 1 and 10000.");
        }

        if (RetainedFileCountLimit is < 1 or > 365)
        {
            errors.Add($"{SectionName}:{nameof(RetainedFileCountLimit)} must be between 1 and 365.");
        }

        if (FileSizeLimitBytes < 1024)
        {
            errors.Add($"{SectionName}:{nameof(FileSizeLimitBytes)} must be at least 1024.");
        }

        if (!Enum.IsDefined(MinimumLevel) || !Enum.IsDefined(ActivityFeedMinimumLevel))
        {
            errors.Add($"{SectionName}: log levels must be Verbose, Debug, Information, Warning, Error or Fatal.");
        }

        return errors;
    }

    /// <summary>The effective log directory.</summary>
    public string ResolveLogDirectory() =>
        string.IsNullOrWhiteSpace(LogDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LineageClassicHunter", "logs")
            : Environment.ExpandEnvironmentVariables(LogDirectory);
}
