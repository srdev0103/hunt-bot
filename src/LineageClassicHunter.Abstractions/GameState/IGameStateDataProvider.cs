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
/// <remarks>
/// Implemented by the Detection module's Screen Analysis Data Provider (HP/MP bars as percentages, the death indicator).
/// It must not depend on the Game State Provider (which collects it).
/// </remarks>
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

    /// <summary>
    /// Name of the memory collection (<c>MemoryInspection:Collections</c>) that becomes <see cref="GameState.Monsters"/>.
    /// Its element fields are named by <see cref="MonsterFieldNames"/>.
    /// </summary>
    public const string MonstersCollection = "Monsters";
}

/// <summary>
/// Field names inside each element of the <see cref="GameStateFieldNames.MonstersCollection"/> memory collection.
/// <see cref="X"/> and <see cref="Y"/> are required; the rest are optional.
/// </summary>
public static class MonsterFieldNames
{
    /// <summary>Stable object ID. When absent, the element's address is used.</summary>
    public const string Id = "Id";
    public const string Name = "Name";
    public const string X = "X";
    public const string Y = "Y";
    public const string MapId = "MapId";

    /// <summary>Current HP; with <see cref="MaxHp"/> gives the HP ratio.</summary>
    public const string Hp = "Hp";
    public const string MaxHp = "MaxHp";

    /// <summary>HP as a percentage 0–100 (used when the game stores HP that way).</summary>
    public const string HpPercent = "HpPercent";
}
