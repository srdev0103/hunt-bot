using Microsoft.Extensions.Options;

namespace LineageClassicHunter.GameStateProvider.Configuration;

/// <summary>Where game-state data comes from.</summary>
public enum GameStateDataSource
{
    /// <summary>The real game client: process/window (Module 2) and memory (Module 3) providers.</summary>
    Live = 0,

    /// <summary>The deterministic simulated game (mock provider) for developing later modules without the game.</summary>
    Simulation,
}

/// <summary>Settings bound from the <c>GameState</c> configuration section.</summary>
public sealed class GameStateSettings
{
    public const string SectionName = "GameState";

    public GameStateDataSource DataSource { get; set; } = GameStateDataSource.Live;

    /// <summary>How often providers are collected and the state rebuilt.</summary>
    public int PollingIntervalMilliseconds { get; set; } = 200;

    /// <summary>Number of simulated monsters (Simulation only).</summary>
    public int SimulatedMonsterCount { get; set; } = 5;

    /// <summary>Seed for the simulated monster layout (Simulation only); the same seed gives the same world.</summary>
    public int SimulationSeed { get; set; } = 1;

    /// <summary>Visual state verification: memory values compared with the screen's.</summary>
    public VisualVerificationSettings VisualVerification { get; set; } = new();

    /// <summary>
    /// Screen-only play: when no provider supplies the player's position but the game window is available, assume the
    /// player at <see cref="Abstractions.GameState.PlayerRelative.Origin"/> (the screen anchor) so that monsters found on
    /// screen can be targeted relative to the player. Off by default: the coordinates are player-relative, not world
    /// coordinates.
    /// </summary>
    public bool PlayerRelativeWhenPositionUnknown { get; set; }

    public TimeSpan PollingInterval => TimeSpan.FromMilliseconds(PollingIntervalMilliseconds);
}

/// <summary>Settings of the visual state verification (<c>GameState:VisualVerification</c>).</summary>
public sealed class VisualVerificationSettings
{
    /// <summary>Largest HP/MP ratio difference (0–1) that still counts as agreement (bars are read in whole percent).</summary>
    public double RatioTolerance { get; set; } = 0.10;

    /// <summary>
    /// Consecutive disagreeing refreshes before a mismatch is reported (ignores the bar animating behind a value change).
    /// </summary>
    public int ConsecutiveMismatches { get; set; } = 5;
}

/// <summary>Validates <see cref="GameStateSettings"/>.</summary>
public sealed class GameStateSettingsValidator : IValidateOptions<GameStateSettings>
{
    public ValidateOptionsResult Validate(string? name, GameStateSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var section = GameStateSettings.SectionName;
        var failures = new List<string>();

        if (!Enum.IsDefined(options.DataSource))
        {
            failures.Add($"{section}:{nameof(options.DataSource)} must be Live or Simulation.");
        }

        if (options.PollingIntervalMilliseconds is < 50 or > 10_000)
        {
            failures.Add($"{section}:{nameof(options.PollingIntervalMilliseconds)} must be between 50 and 10000.");
        }

        if (options.SimulatedMonsterCount is < 0 or > 200)
        {
            failures.Add($"{section}:{nameof(options.SimulatedMonsterCount)} must be between 0 and 200.");
        }

        if (options.VisualVerification.RatioTolerance is < 0 or > 1)
        {
            failures.Add($"{section}:VisualVerification:RatioTolerance must be between 0 and 1.");
        }

        if (options.VisualVerification.ConsecutiveMismatches is < 1 or > 1000)
        {
            failures.Add($"{section}:VisualVerification:ConsecutiveMismatches must be between 1 and 1000.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
