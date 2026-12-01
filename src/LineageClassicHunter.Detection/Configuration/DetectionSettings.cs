using LineageClassicHunter.Abstractions.Geometry;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Detection.Configuration;

/// <summary>A monster template image.</summary>
public sealed class DetectionTemplate
{
    /// <summary>Label reported for matches (normally the monster name).</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Image path (PNG/BMP/JPG); relative paths are resolved from the application directory.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Minimum normalized correlation 0..1 for a match.</summary>
    public double Threshold { get; set; } = 0.85;
}

/// <summary>
/// Settings bound from the <c>Detection</c> configuration section. The screen ↔ world projection is shared with the
/// Automation Engine and lives in the top-level <c>ScreenProjection</c> section (<see cref="ScreenProjection"/>).
/// </summary>
public sealed class DetectionSettings
{
    public const string SectionName = "Detection";

    public bool Enabled { get; set; } = true;

    public int PollingIntervalMilliseconds { get; set; } = 300;

    /// <summary>Only capture while the game window is in the foreground (screen capture sees whatever is on top).</summary>
    public bool RequireForegroundWindow { get; set; } = true;

    /// <summary>Match on grayscale images (faster, robust to tint) instead of colour.</summary>
    public bool Grayscale { get; set; } = true;

    public int MaxDetectionsPerTemplate { get; set; } = 30;

    /// <summary>Boxes overlapping more than this (intersection over union) are merged, keeping the best.</summary>
    public double OverlapThreshold { get; set; } = 0.3;

    public List<DetectionTemplate> Templates { get; set; } = [];

    public TimeSpan PollingInterval => TimeSpan.FromMilliseconds(PollingIntervalMilliseconds);
}

/// <summary>Validates <see cref="DetectionSettings"/>. Template files are checked when loaded (reported as NotConfigured).</summary>
public sealed class DetectionSettingsValidator : IValidateOptions<DetectionSettings>
{
    public ValidateOptionsResult Validate(string? name, DetectionSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var section = DetectionSettings.SectionName;
        var failures = new List<string>();

        if (options.PollingIntervalMilliseconds is < 50 or > 10_000)
        {
            failures.Add($"{section}:{nameof(options.PollingIntervalMilliseconds)} must be between 50 and 10000.");
        }

        if (options.MaxDetectionsPerTemplate is < 1 or > 500)
        {
            failures.Add($"{section}:{nameof(options.MaxDetectionsPerTemplate)} must be between 1 and 500.");
        }

        if (options.OverlapThreshold is < 0 or > 1)
        {
            failures.Add($"{section}:{nameof(options.OverlapThreshold)} must be between 0 and 1.");
        }

        for (var i = 0; i < options.Templates.Count; i++)
        {
            var template = options.Templates[i];
            var label = $"{section}:{nameof(options.Templates)}[{i}]";
            if (string.IsNullOrWhiteSpace(template.Label))
            {
                failures.Add($"{label}.Label must not be empty.");
            }

            if (string.IsNullOrWhiteSpace(template.Path))
            {
                failures.Add($"{label}.Path must not be empty.");
            }

            if (template.Threshold is <= 0 or > 1)
            {
                failures.Add($"{label}.Threshold must be greater than 0 and at most 1.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>Validates the shared <see cref="ScreenProjection"/> settings.</summary>
public sealed class ScreenProjectionValidator : IValidateOptions<ScreenProjection>
{
    public ValidateOptionsResult Validate(string? name, ScreenProjection options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = options.Validate();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
