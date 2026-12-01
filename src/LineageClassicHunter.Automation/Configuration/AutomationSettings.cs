using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Automation.Input;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Automation.Configuration;

/// <summary>Keys for keyboard actions. Names such as <c>F5</c>, <c>Q</c>, <c>1</c>, <c>Space</c>; empty = not configured.</summary>
public sealed class AutomationKeys
{
    /// <summary>Key that drinks a healing potion / casts a heal.</summary>
    public string Heal { get; set; } = string.Empty;

    /// <summary>Key that rests (sits down).</summary>
    public string Rest { get; set; } = string.Empty;
}

/// <summary>Settings bound from the <c>Automation</c> configuration section.</summary>
public sealed class AutomationSettings
{
    public const string SectionName = "Automation";

    /// <summary>When false, commands are recorded but no input is ever sent.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How often the executor checks whether input is due.</summary>
    public int TickIntervalMilliseconds { get; set; } = 50;

    public int ClickHoldMilliseconds { get; set; } = 40;

    public int KeyHoldMilliseconds { get; set; } = 40;

    /// <summary>Minimum gap between two inputs.</summary>
    public int MinInputIntervalMilliseconds { get; set; } = 120;

    /// <summary>Re-click the target this often while attacking.</summary>
    public int AttackRepeatMilliseconds { get; set; } = 1000;

    /// <summary>Re-click the destination this often while moving (approach / search).</summary>
    public int MoveRepeatMilliseconds { get; set; } = 600;

    /// <summary>Press the heal key again this often while healing is requested.</summary>
    public int HealRepeatMilliseconds { get; set; } = 3000;

    /// <summary>Click this many pixels above a monster's feet, to hit its body.</summary>
    public int TargetClickOffsetY { get; set; } = 20;

    /// <summary>Clicks stay at least this far inside the client-area edges.</summary>
    public int ClientMarginPixels { get; set; } = 30;

    /// <summary>When approaching, click this many tiles short of the monster (a move click, not an attack click).</summary>
    public double ApproachStopShortTiles { get; set; } = 1;

    /// <summary>Half-size of the search patrol square around where the hunt started.</summary>
    public double SearchRadiusTiles { get; set; } = 8;

    /// <summary>A search waypoint counts as reached within this distance.</summary>
    public double SearchWaypointToleranceTiles { get; set; } = 1.5;

    /// <summary>Give up on a search waypoint after this long and head for the next.</summary>
    public double SearchWaypointTimeoutSeconds { get; set; } = 8;

    /// <summary>Wait this long after blocked input before trying again.</summary>
    public double FaultBackoffSeconds { get; set; } = 2;

    public AutomationKeys Keys { get; set; } = new();

    public TimeSpan TickInterval => TimeSpan.FromMilliseconds(TickIntervalMilliseconds);
}

public sealed class AutomationSettingsValidator : IValidateOptions<AutomationSettings>
{
    public ValidateOptionsResult Validate(string? name, AutomationSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var section = AutomationSettings.SectionName;
        var failures = new List<string>();

        void Range(int value, int min, int max, string property)
        {
            if (value < min || value > max)
            {
                failures.Add($"{section}:{property} must be between {min} and {max}.");
            }
        }

        Range(options.TickIntervalMilliseconds, 10, 1000, nameof(options.TickIntervalMilliseconds));
        Range(options.ClickHoldMilliseconds, 0, 1000, nameof(options.ClickHoldMilliseconds));
        Range(options.KeyHoldMilliseconds, 0, 1000, nameof(options.KeyHoldMilliseconds));
        Range(options.MinInputIntervalMilliseconds, 0, 10_000, nameof(options.MinInputIntervalMilliseconds));
        Range(options.AttackRepeatMilliseconds, 100, 60_000, nameof(options.AttackRepeatMilliseconds));
        Range(options.MoveRepeatMilliseconds, 100, 60_000, nameof(options.MoveRepeatMilliseconds));
        Range(options.HealRepeatMilliseconds, 100, 60_000, nameof(options.HealRepeatMilliseconds));
        Range(options.TargetClickOffsetY, -500, 500, nameof(options.TargetClickOffsetY));
        Range(options.ClientMarginPixels, 0, 500, nameof(options.ClientMarginPixels));

        if (options.ApproachStopShortTiles < 0 || !(options.SearchRadiusTiles > 0) || !(options.SearchWaypointToleranceTiles > 0)
            || !(options.SearchWaypointTimeoutSeconds > 0) || options.FaultBackoffSeconds < 0)
        {
            failures.Add($"{section}: tile distances and durations must be positive (ApproachStopShortTiles and FaultBackoffSeconds may be 0).");
        }

        foreach (var (property, key) in new[] { ("Keys:Heal", options.Keys.Heal), ("Keys:Rest", options.Keys.Rest) })
        {
            if (!string.IsNullOrWhiteSpace(key) && !VirtualKeys.TryParse(key, out _))
            {
                failures.Add($"{section}:{property} '{key}' is not a known key name (e.g. F5, Q, 1, Space, NumPad1).");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>Validates the shared <see cref="ScreenProjection"/> when the Automation module registers it.</summary>
internal sealed class ScreenProjectionOptionsValidator : IValidateOptions<ScreenProjection>
{
    public ValidateOptionsResult Validate(string? name, ScreenProjection options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = options.Validate();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
