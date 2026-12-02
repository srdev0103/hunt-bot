using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.Abstractions.GameState;

/// <summary>Overall usability of the current game state.</summary>
public enum GameStateStatus
{
    /// <summary>No game data at all (no game process, or no provider available).</summary>
    Unavailable = 0,

    /// <summary>Some data is present, but required data is missing or invalid.</summary>
    Partial,

    /// <summary>Game client running with a usable window, core player data present, no validation errors.</summary>
    Ready,
}

/// <summary>Kind of source a data provider draws from.</summary>
public enum GameDataSourceKind
{
    /// <summary>Windows process and window information (Module 2).</summary>
    Process = 0,

    /// <summary>Memory inspection (Module 3).</summary>
    Memory,

    /// <summary>Screen analysis / OpenCV (Module 5, supplementary).</summary>
    ScreenAnalysis,

    /// <summary>Deterministic simulation for development and testing.</summary>
    Simulation,
}

/// <summary>A position in game-world coordinates.</summary>
public readonly record struct WorldPosition(double X, double Y, int? MapId = null)
{
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);

    /// <summary>Euclidean distance, or null when the positions are on different known maps.</summary>
    public double? DistanceTo(WorldPosition other) =>
        MapId is not null && other.MapId is not null && MapId != other.MapId
            ? null
            : Math.Sqrt(((X - other.X) * (X - other.X)) + ((Y - other.Y) * (Y - other.Y)));
}

/// <summary>State of the game client process and window.</summary>
public sealed record ClientState(
    bool IsProcessRunning,
    int? ProcessId,
    ProcessBitness Bitness,
    bool IsWindowAvailable,
    ScreenRectangle? ClientArea,
    bool IsForeground,
    bool IsMinimized,
    bool IsResponding)
{
    public static ClientState NotRunning { get; } = new(false, null, ProcessBitness.Unknown, false, null, false, false, false);
}

/// <summary>
/// The player character. Every value is optional: a value is null when no provider supplies it
/// or when validation rejected it.
/// </summary>
public sealed record PlayerState
{
    public static PlayerState Empty { get; } = new();

    public string? Name { get; init; }

    public int? Level { get; init; }

    public int? Hp { get; init; }

    public int? MaxHp { get; init; }

    public int? Mp { get; init; }

    public int? MaxMp { get; init; }

    public WorldPosition? Position { get; init; }

    public double? HpRatio => Hp is { } hp && MaxHp is > 0 ? (double)hp / MaxHp.Value : null;

    public double? MpRatio => Mp is { } mp && MaxMp is > 0 ? (double)mp / MaxMp.Value : null;

    public bool? IsAlive => Hp is { } hp ? hp > 0 : null;
}

/// <summary>A monster known to the game state.</summary>
/// <param name="Id">Stable identifier from the source (e.g. an object ID or a detection ID).</param>
/// <param name="Name">Name, if known.</param>
/// <param name="Position">World position.</param>
/// <param name="HpRatio">Remaining HP fraction 0..1, if known.</param>
/// <param name="IsAlive">Whether the monster is alive.</param>
public sealed record MonsterState(long Id, string? Name, WorldPosition Position, double? HpRatio, bool IsAlive);

public enum ValidationSeverity
{
    Warning = 0,

    /// <summary>The offending value was rejected and removed from the state.</summary>
    Error,
}

/// <summary>A data-quality problem found while building the state.</summary>
/// <param name="Severity">Warning or error.</param>
/// <param name="Subject">What the issue is about (e.g. <c>Player.Hp</c>, <c>Memory</c>).</param>
/// <param name="Message">Explanation.</param>
public sealed record StateValidationIssue(ValidationSeverity Severity, string Subject, string Message);

/// <summary>Availability of one data provider in the latest refresh.</summary>
public sealed record ProviderStatus(string Name, GameDataSourceKind Kind, bool IsAvailable, string? Detail);

/// <summary>Which kind of provider supplied each player value in the merged state (null = not supplied).</summary>
/// <remarks>
/// HP and MP are always taken as a pair (value and maximum) from one provider, so one source describes both. A screen
/// source supplies percentages (maximum 100), which the dashboard shows as such.
/// </remarks>
public sealed record PlayerValueSources(GameDataSourceKind? Hp, GameDataSourceKind? Mp, GameDataSourceKind? Position)
{
    public static PlayerValueSources None { get; } = new(null, null, null);
}

/// <summary>
/// The centralized, validated game state. Immutable; a new instance is published whenever content changes.
/// </summary>
/// <param name="Sequence">Increments with every published change (0 = initial).</param>
/// <param name="Timestamp">When this content was produced.</param>
/// <param name="Status">Overall usability.</param>
/// <param name="Client">Game client process/window state.</param>
/// <param name="Player">Player character.</param>
/// <param name="Monsters">Known monsters.</param>
/// <param name="Issues">Validation issues found while building this state.</param>
/// <param name="Providers">Availability of every provider.</param>
public sealed record GameState(
    long Sequence,
    DateTimeOffset Timestamp,
    GameStateStatus Status,
    ClientState Client,
    PlayerState Player,
    IReadOnlyList<MonsterState> Monsters,
    IReadOnlyList<StateValidationIssue> Issues,
    IReadOnlyList<ProviderStatus> Providers)
{
    public static GameState Initial { get; } =
        new(0, DateTimeOffset.MinValue, GameStateStatus.Unavailable, ClientState.NotRunning, PlayerState.Empty, [], [], []);

    /// <summary>Which kind of provider supplied HP, MP and position (additive; <see cref="PlayerValueSources.None"/> by default).</summary>
    public PlayerValueSources ValueSources { get; init; } = PlayerValueSources.None;

    public bool HasErrors => Issues.Any(i => i.Severity == ValidationSeverity.Error);

    /// <summary>True when everything except <see cref="Sequence"/> and <see cref="Timestamp"/> is equal.</summary>
    public bool HasSameContent(GameState other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Status == other.Status
            && Client == other.Client
            && Player == other.Player
            && Monsters.SequenceEqual(other.Monsters)
            && Issues.SequenceEqual(other.Issues)
            && Providers.SequenceEqual(other.Providers)
            && ValueSources == other.ValueSources;
    }

    public bool Equals(GameState? other) =>
        other is not null && Sequence == other.Sequence && Timestamp == other.Timestamp && HasSameContent(other);

    public override int GetHashCode() => HashCode.Combine(Sequence, Timestamp, Status);
}

/// <summary>Raised when a new <see cref="GameState"/> is published.</summary>
public sealed class GameStateChangedEventArgs(GameState previous, GameState current) : EventArgs
{
    public GameState Previous { get; } = previous;

    public GameState Current { get; } = current;
}
