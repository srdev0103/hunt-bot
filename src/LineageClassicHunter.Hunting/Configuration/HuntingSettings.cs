using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Hunting.Configuration;

/// <summary>Settings bound from the <c>Hunting</c> configuration section.</summary>
public sealed class HuntingSettings
{
    public const string SectionName = "Hunting";

    /// <summary>How often the state machine runs a decision step while hunting.</summary>
    public int TickIntervalMilliseconds { get; set; } = 200;

    /// <summary>How long the game state may be unavailable during a hunt before entering Error.</summary>
    public double GameUnavailableGraceSeconds { get; set; } = 5;

    /// <summary>Retry automatically from Error (game unavailable / internal fault). Player death always needs the user.</summary>
    public bool AutoRecover { get; set; } = true;

    /// <summary>Wait at least this long in Error before an automatic retry.</summary>
    public double ErrorRetryIntervalSeconds { get; set; } = 5;

    /// <summary>Automatic retries allowed before the session is stopped. Reset when an attack succeeds.</summary>
    public int MaxRecoveryAttempts { get; set; } = 3;

    /// <summary>Short Recovery phase after a kill (e.g. for loot to drop) before searching again.</summary>
    public double PostKillRecoverySeconds { get; set; } = 1;

    /// <summary>
    /// A target that vanishes while being attacked counts as a <i>probable</i> kill only if its last known HP ratio is at
    /// most this (or unknown); above it, the target is counted as lost (e.g. it walked out of the client's object list).
    /// </summary>
    public double VanishedKillMaxHpRatio { get; set; } = 0.5;

    public TimeSpan TickInterval => TimeSpan.FromMilliseconds(TickIntervalMilliseconds);
}

public sealed class HuntingSettingsValidator : IValidateOptions<HuntingSettings>
{
    public ValidateOptionsResult Validate(string? name, HuntingSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var section = HuntingSettings.SectionName;
        var failures = new List<string>();
        if (options.TickIntervalMilliseconds is < 50 or > 5000)
        {
            failures.Add($"{section}:{nameof(options.TickIntervalMilliseconds)} must be between 50 and 5000.");
        }

        if (options.GameUnavailableGraceSeconds < 0 || options.ErrorRetryIntervalSeconds < 0 || options.PostKillRecoverySeconds < 0)
        {
            failures.Add($"{section}: durations must not be negative.");
        }

        if (options.VanishedKillMaxHpRatio is < 0 or > 1 || double.IsNaN(options.VanishedKillMaxHpRatio))
        {
            failures.Add($"{section}:{nameof(options.VanishedKillMaxHpRatio)} must be between 0 and 1.");
        }

        if (options.MaxRecoveryAttempts is < 0 or > 100)
        {
            failures.Add($"{section}:{nameof(options.MaxRecoveryAttempts)} must be between 0 and 100.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
