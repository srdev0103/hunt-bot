using LineageClassicHunter.Abstractions.GameState;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Detection.Configuration;

/// <summary>Direction in which a bar fills (where 0 % is).</summary>
public enum BarDirection
{
    /// <summary>Empty at the left, full at the right (the usual case).</summary>
    LeftToRight = 0,
    RightToLeft,
    BottomToTop,
    TopToBottom,
}

/// <summary>A rectangle in game client-area pixels.</summary>
public sealed class RegionSettings
{
    public int X { get; set; }

    public int Y { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }
}

/// <summary>A status bar read from the screen (e.g. the HP bar).</summary>
/// <remarks>
/// A pixel counts as "bar colour" when its HSV value is within the configured ranges (OpenCV ranges: hue 0–179,
/// saturation and value 0–255). Along the fill direction, a line of pixels counts as filled when at least
/// <see cref="MinLineCoverage"/> of it is bar colour; the fill is the position of the last filled line.
/// </remarks>
public sealed class BarSettings
{
    /// <summary><c>Player.Hp</c> or <c>Player.Mp</c>.</summary>
    public string Field { get; set; } = string.Empty;

    public RegionSettings Region { get; set; } = new();

    public BarDirection Direction { get; set; } = BarDirection.LeftToRight;

    public int HueMin { get; set; }

    public int HueMax { get; set; } = 179;

    public int SaturationMin { get; set; } = 100;

    public int SaturationMax { get; set; } = 255;

    public int ValueMin { get; set; } = 100;

    public int ValueMax { get; set; } = 255;

    /// <summary>Fraction (0–1) of a line's pixels that must be bar colour for the line to count as filled.</summary>
    public double MinLineCoverage { get; set; } = 0.5;
}

/// <summary>A visual state indicator found by template matching in a region (e.g. the death screen).</summary>
public sealed class IndicatorSettings
{
    /// <summary>Known indicator name; currently <c>Player.Dead</c>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Template image (PNG/BMP/JPG); relative paths are resolved from the application directory.</summary>
    public string Template { get; set; } = string.Empty;

    /// <summary>Where to look, in client-area pixels; an empty region means the whole client area.</summary>
    public RegionSettings Region { get; set; } = new();

    /// <summary>Minimum normalized correlation 0..1.</summary>
    public double Threshold { get; set; } = 0.85;
}

/// <summary>Settings bound from the <c>ScreenAnalysis</c> configuration section (supplementary visual state data).</summary>
public sealed class ScreenAnalysisSettings
{
    public const string SectionName = "ScreenAnalysis";

    /// <summary>Indicator names the screen analysis understands.</summary>
    public static readonly IReadOnlyList<string> KnownIndicators = [IndicatorNames.PlayerDead];

    /// <summary>Bar fields the screen analysis understands.</summary>
    public static readonly IReadOnlyList<string> KnownBars = [GameStateFieldNames.PlayerHp, GameStateFieldNames.PlayerMp];

    public bool Enabled { get; set; } = true;

    public int PollingIntervalMilliseconds { get; set; } = 250;

    /// <summary>Only analyse while the game window is in the foreground (screen capture sees whatever is on top).</summary>
    public bool RequireForegroundWindow { get; set; } = true;

    public List<BarSettings> Bars { get; set; } = [];

    public List<IndicatorSettings> Indicators { get; set; } = [];

    public TimeSpan PollingInterval => TimeSpan.FromMilliseconds(PollingIntervalMilliseconds);

    /// <summary>True when there is anything to analyse.</summary>
    public bool IsConfigured => Bars.Count > 0 || Indicators.Count > 0;
}

/// <summary>Names of visual state indicators.</summary>
public static class IndicatorNames
{
    /// <summary>The player is dead (e.g. a death or restart screen is shown).</summary>
    public const string PlayerDead = "Player.Dead";
}

public sealed class ScreenAnalysisSettingsValidator : IValidateOptions<ScreenAnalysisSettings>
{
    public ValidateOptionsResult Validate(string? name, ScreenAnalysisSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var section = ScreenAnalysisSettings.SectionName;
        var failures = new List<string>();
        if (options.PollingIntervalMilliseconds is < 50 or > 10_000)
        {
            failures.Add($"{section}:{nameof(options.PollingIntervalMilliseconds)} must be between 50 and 10000.");
        }

        for (var i = 0; i < options.Bars.Count; i++)
        {
            var bar = options.Bars[i];
            var label = $"{section}:Bars:{i}";
            if (!ScreenAnalysisSettings.KnownBars.Contains(bar.Field, StringComparer.Ordinal))
            {
                failures.Add($"{label}.Field must be one of {string.Join(", ", ScreenAnalysisSettings.KnownBars)}.");
            }

            if (bar.Region.Width <= 0 || bar.Region.Height <= 0 || bar.Region.X < 0 || bar.Region.Y < 0)
            {
                failures.Add($"{label}.Region must have a non-negative position and a positive size.");
            }

            if (bar.HueMin is < 0 or > 179 || bar.HueMax is < 0 or > 179
                || bar.SaturationMin is < 0 or > 255 || bar.SaturationMax is < 0 or > 255
                || bar.ValueMin is < 0 or > 255 || bar.ValueMax is < 0 or > 255
                || bar.SaturationMin > bar.SaturationMax || bar.ValueMin > bar.ValueMax)
            {
                failures.Add($"{label}: HSV ranges must be hue 0–179, saturation/value 0–255, with min ≤ max (a hue range may wrap: HueMin > HueMax).");
            }

            if (bar.MinLineCoverage is <= 0 or > 1)
            {
                failures.Add($"{label}.MinLineCoverage must be greater than 0 and at most 1.");
            }
        }

        if (options.Bars.GroupBy(b => b.Field, StringComparer.Ordinal).Any(g => g.Count() > 1))
        {
            failures.Add($"{section}:Bars: each field may be configured once.");
        }

        for (var i = 0; i < options.Indicators.Count; i++)
        {
            var indicator = options.Indicators[i];
            var label = $"{section}:Indicators:{i}";
            if (!ScreenAnalysisSettings.KnownIndicators.Contains(indicator.Name, StringComparer.Ordinal))
            {
                failures.Add($"{label}.Name must be one of {string.Join(", ", ScreenAnalysisSettings.KnownIndicators)}.");
            }

            if (string.IsNullOrWhiteSpace(indicator.Template))
            {
                failures.Add($"{label}.Template must not be empty.");
            }

            if (indicator.Region.X < 0 || indicator.Region.Y < 0 || indicator.Region.Width < 0 || indicator.Region.Height < 0)
            {
                failures.Add($"{label}.Region must not be negative.");
            }

            if (indicator.Threshold is <= 0 or > 1)
            {
                failures.Add($"{label}.Threshold must be greater than 0 and at most 1.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
