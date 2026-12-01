using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Core.Configuration;

/// <summary>Validates <see cref="ApplicationSettings"/> when they are first resolved.</summary>
public sealed class ApplicationSettingsValidator : IValidateOptions<ApplicationSettings>
{
    public ValidateOptionsResult Validate(string? name, ApplicationSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.Title))
        {
            failures.Add($"{ApplicationSettings.SectionName}:{nameof(ApplicationSettings.Title)} must not be empty.");
        }

        if (options.ShutdownTimeoutSeconds is < ApplicationSettings.MinShutdownTimeoutSeconds or > ApplicationSettings.MaxShutdownTimeoutSeconds)
        {
            failures.Add(
                $"{ApplicationSettings.SectionName}:{nameof(ApplicationSettings.ShutdownTimeoutSeconds)} must be between " +
                $"{ApplicationSettings.MinShutdownTimeoutSeconds} and {ApplicationSettings.MaxShutdownTimeoutSeconds}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
