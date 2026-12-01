namespace LineageClassicHunter.Abstractions.GameState;

/// <summary>
/// What one data provider knows right now. Any part may be null when the provider does not supply it.
/// </summary>
/// <param name="ProviderName">Provider name.</param>
/// <param name="Kind">Source kind.</param>
/// <param name="IsAvailable">False when the provider currently has no data (e.g. not attached).</param>
/// <param name="Client">Client process/window state, if supplied.</param>
/// <param name="Player">Player data, if supplied (individual values may be null).</param>
/// <param name="Monsters">Monster list, if supplied.</param>
/// <param name="Issues">Data-quality issues the provider detected.</param>
/// <param name="Detail">Explanation when unavailable.</param>
public sealed record GameStateContribution(
    string ProviderName,
    GameDataSourceKind Kind,
    bool IsAvailable,
    ClientState? Client,
    PlayerState? Player,
    IReadOnlyList<MonsterState>? Monsters,
    IReadOnlyList<StateValidationIssue> Issues,
    string? Detail)
{
    public static GameStateContribution Unavailable(string providerName, GameDataSourceKind kind, string detail, IReadOnlyList<StateValidationIssue>? issues = null) =>
        new(providerName, kind, false, null, null, null, issues ?? [], detail);
}

/// <summary>
/// A source of game-state data. The Game State Provider collects every registered provider on each
/// refresh and merges them: for each value, the available provider with the highest <see cref="Priority"/> wins.
/// </summary>
/// <remarks><see cref="Collect"/> must be fast and non-blocking: return the provider's latest known data.</remarks>
public interface IGameStateDataProvider
{
    string Name { get; }

    GameDataSourceKind Kind { get; }

    /// <summary>Higher wins when several providers supply the same value.</summary>
    int Priority { get; }

    GameStateContribution Collect();
}

/// <summary>Process-based data provider (client process and window state).</summary>
public interface IProcessDataProvider : IGameStateDataProvider;

/// <summary>Memory-based data provider (values read by Memory Inspection).</summary>
public interface IMemoryDataProvider : IGameStateDataProvider;

/// <summary>
/// Screen-analysis data provider (supplementary visual analysis).
/// </summary>
/// <remarks>Contract only in Phase 4; the OpenCV-based implementation belongs to Phase 5.</remarks>
public interface IScreenAnalysisDataProvider : IGameStateDataProvider;

/// <summary>
/// Naming convention connecting Memory Inspection fields to game-state values: a memory field named
/// <see cref="PlayerHp"/> (configured under <c>MemoryInspection:Fields</c>) becomes <see cref="PlayerState.Hp"/>.
/// Fields with other names are ignored by the game state (they remain available for analysis).
/// </summary>
public static class GameStateFieldNames
{
    public const string PlayerName = "Player.Name";
    public const string PlayerLevel = "Player.Level";
    public const string PlayerHp = "Player.Hp";
    public const string PlayerMaxHp = "Player.MaxHp";
    public const string PlayerMp = "Player.Mp";
    public const string PlayerMaxMp = "Player.MaxMp";
    public const string PlayerX = "Player.X";
    public const string PlayerY = "Player.Y";
    public const string PlayerMapId = "Player.MapId";

    public static IReadOnlyList<string> All { get; } =
        [PlayerName, PlayerLevel, PlayerHp, PlayerMaxHp, PlayerMp, PlayerMaxMp, PlayerX, PlayerY, PlayerMapId];
}
