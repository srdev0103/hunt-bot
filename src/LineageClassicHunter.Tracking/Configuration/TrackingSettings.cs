using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Tracking.Configuration;

/// <summary>Settings bound from the <c>Tracking</c> configuration section.</summary>
public sealed class TrackingSettings
{
    public const string SectionName = "Tracking";

    /// <summary>Maximum world distance between a detection and a track for them to be associated.</summary>
    public double GateDistance { get; set; } = 2.0;

    /// <summary>Consecutive detection frames a visual-only track may go unconfirmed before it is dropped.</summary>
    public int MaxMissedFrames { get; set; } = 3;

    /// <summary>Exponential smoothing factor for velocity (1 = use only the latest movement).</summary>
    public double VelocitySmoothing { get; set; } = 0.5;

    /// <summary>Create tracks for detections that match no game-state monster.</summary>
    public bool IncludeVisualOnlyTracks { get; set; } = true;

    /// <summary>Only associate a detection with a track whose name equals the detection label (when the name is known).</summary>
    public bool RequireLabelMatch { get; set; } = true;

    /// <summary>
    /// A visual-only track not confirmed for this long is dropped, even when no new detection frames arrive (e.g. the
    /// game window lost the foreground, so detection stopped). Complements <see cref="MaxMissedFrames"/>.
    /// </summary>
    public double MaxVisualTrackAgeSeconds { get; set; } = 3;

    /// <summary>How often the tracker re-checks track ages when nothing else changes (it is otherwise event-driven).</summary>
    public int AgeingIntervalMilliseconds { get; set; } = 500;

    public TimeSpan AgeingInterval => TimeSpan.FromMilliseconds(AgeingIntervalMilliseconds);
}

public sealed class TrackingSettingsValidator : IValidateOptions<TrackingSettings>
{
    public ValidateOptionsResult Validate(string? name, TrackingSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        var section = TrackingSettings.SectionName;
        if (!(options.GateDistance > 0))
        {
            failures.Add($"{section}:{nameof(options.GateDistance)} must be positive.");
        }

        if (options.MaxMissedFrames is < 0 or > 1000)
        {
            failures.Add($"{section}:{nameof(options.MaxMissedFrames)} must be between 0 and 1000.");
        }

        if (options.VelocitySmoothing is <= 0 or > 1)
        {
            failures.Add($"{section}:{nameof(options.VelocitySmoothing)} must be greater than 0 and at most 1.");
        }

        if (!(options.MaxVisualTrackAgeSeconds > 0))
        {
            failures.Add($"{section}:{nameof(options.MaxVisualTrackAgeSeconds)} must be positive.");
        }

        if (options.AgeingIntervalMilliseconds is < 50 or > 10_000)
        {
            failures.Add($"{section}:{nameof(options.AgeingIntervalMilliseconds)} must be between 50 and 10000.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
