using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Monitoring.Configuration;

/// <summary>Settings bound from the <c>Monitoring</c> configuration section (Module 10).</summary>
public sealed class MonitoringSettings
{
    public const string SectionName = "Monitoring";

    /// <summary>Number of activity records kept in memory (all of them are also written to the log).</summary>
    public int ActivityCapacity { get; set; } = 500;

    /// <summary>Number of completed hunting sessions kept for the session history.</summary>
    public int SessionHistoryCapacity { get; set; } = 20;
}

public sealed class MonitoringSettingsValidator : IValidateOptions<MonitoringSettings>
{
    public ValidateOptionsResult Validate(string? name, MonitoringSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var section = MonitoringSettings.SectionName;
        var failures = new List<string>();
        if (options.ActivityCapacity is < 1 or > 100_000)
        {
            failures.Add($"{section}:{nameof(options.ActivityCapacity)} must be between 1 and 100000.");
        }

        if (options.SessionHistoryCapacity is < 1 or > 1000)
        {
            failures.Add($"{section}:{nameof(options.SessionHistoryCapacity)} must be between 1 and 1000.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
