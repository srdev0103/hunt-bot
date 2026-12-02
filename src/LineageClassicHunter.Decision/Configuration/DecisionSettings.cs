using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Decision.Configuration;

/// <summary>How distances are measured in world units.</summary>
public enum DistanceMetric
{
    /// <summary>max(|dx|, |dy|): tile games where a diagonal step costs one move.</summary>
    Chebyshev = 0,

    /// <summary>Straight-line distance.</summary>
    Euclidean,

    /// <summary>|dx| + |dy|: grid movement without diagonals.</summary>
    Manhattan,
}

/// <summary>Settings bound from the <c>Decision</c> configuration section. All distances are in world units (tiles).</summary>
public sealed class DecisionSettings
{
    public const string SectionName = "Decision";

    // ---- Distance evaluation ----
    public DistanceMetric DistanceMetric { get; set; } = DistanceMetric.Chebyshev;

    /// <summary>Within this distance the target can be attacked (1 = adjacent tile for melee).</summary>
    public double AttackRange { get; set; } = 1;

    /// <summary>New targets are only acquired within this distance.</summary>
    public double MaxTargetDistance { get; set; } = 12;

    /// <summary>An engaged target is kept while within this (larger) distance, so it is not dropped while it flees a little.</summary>
    public double LeashDistance { get; set; } = 16;

    // ---- Target priority rules ----

    /// <summary>Per-monster priority (higher = preferred), by name, case-insensitive. Unlisted monsters have priority 0.</summary>
    public Dictionary<string, int> TargetPriorities { get; set; } = [];

    /// <summary>If not empty, only these monsters are targeted.</summary>
    public List<string> AllowedTargets { get; set; } = [];

    /// <summary>Monsters never targeted.</summary>
    public List<string> IgnoredTargets { get; set; } = [];

    /// <summary>Score = priority × PriorityWeight + (1 − HP ratio) × LowHpWeight − distance × DistanceWeight.</summary>
    public double PriorityWeight { get; set; } = 10;

    public double LowHpWeight { get; set; } = 5;

    public double DistanceWeight { get; set; } = 1;

    // ---- Target switching ----

    /// <summary>Another monster must score this much more than the engaged target before switching (prevents flip-flopping).</summary>
    public double SwitchMargin { get; set; } = 5;

    /// <summary>An engaged target with no progress (HP not falling, distance not shrinking) for this long is abandoned.</summary>
    /// <remarks>Not applied to a target within <see cref="AttackRange"/> whose HP is unknown; see <see cref="UnknownHpAttackTimeoutSeconds"/>.</remarks>
    public double StuckTimeoutSeconds { get; set; } = 8;

    /// <summary>
    /// Upper bound for attacking a target within <see cref="AttackRange"/> whose HP is unknown (e.g. a visual-only track):
    /// without HP there is no evidence of damage, so only this timeout protects against attacking an unhittable target
    /// forever. 0 disables it (such a target is then only left when it dies, vanishes, leaves the leash range or is
    /// outscored by <see cref="SwitchMargin"/>).
    /// </summary>
    public double UnknownHpAttackTimeoutSeconds { get; set; } = 60;

    /// <summary>An abandoned (stuck) target is ignored for this long.</summary>
    public double IgnoreStuckTargetSeconds { get; set; } = 30;

    /// <summary>Distance decrease that counts as progress while approaching.</summary>
    public double ProgressDistance { get; set; } = 0.5;

    /// <summary>
    /// HP decrease (0-1) that counts as damage. Small enough for a single hit, large enough that HP-bar noise is not
    /// mistaken for damage (the HP baseline follows regeneration upward, so noise must not count).
    /// </summary>
    public double ProgressHpRatio { get; set; } = 0.02;

    /// <summary>
    /// A target within <see cref="AttackRange"/> whose HP has not fallen by <see cref="ProgressHpRatio"/> overall for this
    /// long is abandoned, even if individual hits land (it regenerates as fast as it is hit). 0 disables it.
    /// </summary>
    public double NetProgressTimeoutSeconds { get; set; } = 24;

    // ---- Target selection validation ----

    /// <summary>Tracks not confirmed for longer than this are not targeted.</summary>
    public double MaxTrackAgeSeconds { get; set; } = 2;

    public bool AllowVisualOnlyTargets { get; set; } = true;

    public double MinVisualConfidence { get; set; } = 0.85;

    // ---- Survival rules ----

    /// <summary>Use healing at or below this HP ratio.</summary>
    public double HealHpRatio { get; set; } = 0.5;

    public double HealingCooldownSeconds { get; set; } = 3;

    /// <summary>Rest (when not engaged) below this HP ratio...</summary>
    public double RestHpRatio { get; set; } = 0.6;

    /// <summary>...or below this MP ratio...</summary>
    public double RestMpRatio { get; set; } = 0.2;

    /// <summary>...and keep resting until HP reaches this ratio.</summary>
    public double RestUntilHpRatio { get; set; } = 0.9;
}

public sealed class DecisionSettingsValidator : IValidateOptions<DecisionSettings>
{
    public ValidateOptionsResult Validate(string? name, DecisionSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var section = DecisionSettings.SectionName;
        var failures = new List<string>();

        void Require(bool condition, string message)
        {
            if (!condition)
            {
                failures.Add($"{section}: {message}");
            }
        }

        static bool Ratio(double value) => value is >= 0 and <= 1;

        Require(Enum.IsDefined(options.DistanceMetric), "DistanceMetric must be Chebyshev, Euclidean or Manhattan.");
        Require(options.AttackRange > 0, "AttackRange must be positive.");
        Require(options.MaxTargetDistance >= options.AttackRange, "MaxTargetDistance must be at least AttackRange.");
        Require(options.LeashDistance >= options.MaxTargetDistance, "LeashDistance must be at least MaxTargetDistance.");
        Require(options.PriorityWeight >= 0 && options.LowHpWeight >= 0 && options.DistanceWeight >= 0, "Weights must not be negative.");
        Require(options.SwitchMargin >= 0, "SwitchMargin must not be negative.");
        Require(options.StuckTimeoutSeconds > 0 && options.IgnoreStuckTargetSeconds >= 0, "StuckTimeoutSeconds must be positive and IgnoreStuckTargetSeconds not negative.");
        Require(options.UnknownHpAttackTimeoutSeconds >= 0, "UnknownHpAttackTimeoutSeconds must not be negative (0 disables it).");
        Require(options.ProgressDistance >= 0, "ProgressDistance must not be negative.");
        Require(options.ProgressHpRatio is >= 0 and < 1, "ProgressHpRatio must be at least 0 and less than 1.");
        Require(options.NetProgressTimeoutSeconds >= 0, "NetProgressTimeoutSeconds must not be negative (0 disables it).");
        Require(options.MaxTrackAgeSeconds > 0, "MaxTrackAgeSeconds must be positive.");
        Require(Ratio(options.MinVisualConfidence), "MinVisualConfidence must be between 0 and 1.");
        Require(Ratio(options.HealHpRatio) && Ratio(options.RestHpRatio) && Ratio(options.RestMpRatio) && Ratio(options.RestUntilHpRatio), "HP/MP ratios must be between 0 and 1.");
        Require(options.RestUntilHpRatio >= options.RestHpRatio, "RestUntilHpRatio must be at least RestHpRatio.");
        Require(options.HealingCooldownSeconds >= 0, "HealingCooldownSeconds must not be negative.");
        Require(options.TargetPriorities.Keys.All(k => !string.IsNullOrWhiteSpace(k)), "TargetPriorities names must not be empty.");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
