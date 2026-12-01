using Microsoft.Extensions.Options;

namespace LineageClassicHunter.WindowsIntegration.Configuration;

/// <summary>Validates <see cref="WindowsIntegrationSettings"/>.</summary>
public sealed class WindowsIntegrationSettingsValidator : IValidateOptions<WindowsIntegrationSettings>
{
    private static readonly char[] InvalidNameCharacters = [.. Path.GetInvalidFileNameChars()];

    public ValidateOptionsResult Validate(string? name, WindowsIntegrationSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var section = WindowsIntegrationSettings.SectionName;
        var failures = new List<string>();

        if (options.PollingIntervalMilliseconds is < WindowsIntegrationSettings.MinPollingIntervalMilliseconds
            or > WindowsIntegrationSettings.MaxPollingIntervalMilliseconds)
        {
            failures.Add(
                $"{section}:{nameof(options.PollingIntervalMilliseconds)} must be between " +
                $"{WindowsIntegrationSettings.MinPollingIntervalMilliseconds} and {WindowsIntegrationSettings.MaxPollingIntervalMilliseconds}.");
        }

        foreach (var processName in options.GameProcessNames)
        {
            if (string.IsNullOrWhiteSpace(processName))
            {
                failures.Add($"{section}:{nameof(options.GameProcessNames)} must not contain empty entries.");
            }
            else if (processName.IndexOfAny(InvalidNameCharacters) >= 0)
            {
                failures.Add($"{section}:{nameof(options.GameProcessNames)} entry '{processName}' must be a process name, not a path.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
