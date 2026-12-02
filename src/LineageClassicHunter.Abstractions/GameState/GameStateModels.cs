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

    /// <summary>
    /// Not a provider: no source knows the player's position, so it is <b>assumed</b> at the screen anchor
    /// (<see cref="PlayerRelative.Origin"/>, <c>GameState:PlayerRelativeWhenPositionUnknown</c>). Only used in
    /// <see cref="PlayerValueSources.Position"/>.
    /// </summary>
    PlayerRelative,
}

/// <summary>
/// Player-relative (screen-only) coordinates: when no source supplies the player's position (e.g. memory reads are
/// denied), the player is placed at <see cref="Origin"/>, which the screen projection maps to the player's anchor point in
/// the game view. Monsters found on screen are then positioned relative to the player, so distances and clicks work, but
/// the coordinates move with the player: they are not world coordinates.
/// </summary>
public static class PlayerRelative
{
    /// <summary>The assumed player position (no map).</summary>
    public static WorldPosition Origin { get; } = new(0, 0);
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

/// <summary>Outcome of comparing one fact between independent sources.</summary>
public enum VerificationStatus
{
    /// <summary>Not both sources supply a usable value (nothing to compare).</summary>
    NotPossible = 0,

    /// <summary>The sources agree (within the tolerance).</summary>
    Verified,

    /// <summary>The sources have disagreed for several consecutive refreshes.</summary>
    Mismatch,
}

/// <summary>Verification of one fact.</summary>
/// <param name="Status">Outcome.</param>
/// <param name="Detail">The compared values or why no comparison is possible.</param>
public sealed record FactVerification(VerificationStatus Status, string? Detail)
{
    public static FactVerification NotPossible { get; } = new(VerificationStatus.NotPossible, null);
}

/// <summary>
/// Visual state verification (spec 2.1.D): memory values compared with the screen's, from the providers' own (raw)
/// contributions before they are merged.
/// </summary>
/// <param name="Hp">HP ratio, memory vs screen.</param>
/// <param name="Mp">MP ratio, memory vs screen.</param>
/// <param name="Alive">Alive (HP above 0) vs the screen (HP bar or death indicator).</param>
public sealed record VisualVerification(FactVerification Hp, FactVerification Mp, FactVerification Alive)
{
    public static VisualVerification NotPossible { get; } = new(FactVerification.NotPossible, FactVerification.NotPossible, FactVerification.NotPossible);

    /// <summary>Mismatch if any fact mismatches; Verified if at least one is verified; otherwise NotPossible.</summary>
    public VerificationStatus Overall =>
        new[] { Hp, Mp, Alive }.Any(f => f.Status == VerificationStatus.Mismatch) ? VerificationStatus.Mismatch
        : new[] { Hp, Mp, Alive }.Any(f => f.Status == VerificationStatus.Verified) ? VerificationStatus.Verified
        : VerificationStatus.NotPossible;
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

    /// <summary>Memory compared with the screen (additive; <see cref="VisualVerification.NotPossible"/> by default).</summary>
    public VisualVerification Verification { get; init; } = VisualVerification.NotPossible;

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
            && ValueSources == other.ValueSources
            && Verification == other.Verification;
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
