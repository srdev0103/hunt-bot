using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Detection.Configuration;

/// <summary>How screen offsets map to world offsets.</summary>
public enum ProjectionMode
{
    /// <summary>Diamond (isometric) tiles of <see cref="ProjectionSettings.TileWidth"/> x <see cref="ProjectionSettings.TileHeight"/> pixels.</summary>
    Isometric = 0,

    /// <summary>Axis-aligned: <see cref="ProjectionSettings.TileWidth"/> and <see cref="ProjectionSettings.TileHeight"/> pixels per world unit.</summary>
    Linear,
}

/// <summary>Screen-to-world projection. Verify it by comparing a detection with a monster's memory position.</summary>
public sealed class ProjectionSettings
{
    public ProjectionMode Mode { get; set; } = ProjectionMode.Isometric;

    public double TileWidth { get; set; } = 64;

    public double TileHeight { get; set; } = 32;

    /// <summary>Player's screen position in client pixels; null means the client-area centre.</summary>
    public double? PlayerScreenX { get; set; }

    public double? PlayerScreenY { get; set; }

    /// <summary>Where a monster "stands" inside its box, as a fraction of the height from the top (feet ≈ 0.9).</summary>
    public double FootRatio { get; set; } = 0.9;
}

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

/// <summary>Settings bound from the <c>Detection</c> configuration section.</summary>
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

    public ProjectionSettings Projection { get; set; } = new();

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

        var projection = options.Projection;
        if (!Enum.IsDefined(projection.Mode))
        {
            failures.Add($"{section}:Projection:Mode must be Isometric or Linear.");
        }

        if (projection.TileWidth <= 0 || projection.TileHeight <= 0)
        {
            failures.Add($"{section}:Projection: TileWidth and TileHeight must be positive.");
        }

        if (projection.FootRatio is < 0 or > 1)
        {
            failures.Add($"{section}:Projection:FootRatio must be between 0 and 1.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
