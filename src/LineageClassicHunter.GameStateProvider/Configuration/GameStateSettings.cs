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

    public TimeSpan PollingInterval => TimeSpan.FromMilliseconds(PollingIntervalMilliseconds);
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

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
