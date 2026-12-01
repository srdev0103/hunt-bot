using LineageClassicHunter.Abstractions.GameState;

namespace LineageClassicHunter.Abstractions.Tracking;

/// <summary>Where a track's information came from.</summary>
[Flags]
public enum TrackSources
{
    None = 0,

    /// <summary>The game state's monster list (memory, or simulation), which has stable IDs.</summary>
    GameState = 1,

    /// <summary>Visual detection (OpenCV).</summary>
    Visual = 2,
}

/// <summary>Velocity in world units per second.</summary>
public readonly record struct WorldVelocity(double X, double Y)
{
    public static WorldVelocity Zero { get; } = new(0, 0);

    public double Speed => Math.Sqrt((X * X) + (Y * Y));
}

/// <summary>A monster followed over time.</summary>
/// <param name="TrackId">Tracker-assigned identity, stable for the track's lifetime.</param>
/// <param name="SourceId">The game-state monster ID, when the track is backed by the game state.</param>
/// <param name="Name">Name or template label.</param>
/// <param name="Position">Latest position (game state is authoritative when present).</param>
/// <param name="Velocity">Smoothed velocity.</param>
/// <param name="HpRatio">HP fraction, when known.</param>
/// <param name="IsAlive">Alive flag (visual-only tracks are assumed alive).</param>
/// <param name="Sources">Sources that confirmed the track in its latest update.</param>
/// <param name="FirstSeen">When the track was created.</param>
/// <param name="LastSeen">When the track was last confirmed.</param>
/// <param name="MissedUpdates">Consecutive updates without confirmation.</param>
/// <param name="Confidence">1.0 for game-state tracks, otherwise the latest detection confidence.</param>
public sealed record TrackedMonster(
    long TrackId,
    long? SourceId,
    string? Name,
    WorldPosition Position,
    WorldVelocity Velocity,
    double? HpRatio,
    bool IsAlive,
    TrackSources Sources,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    int MissedUpdates,
    double Confidence);

/// <summary>The tracker's current view.</summary>
public sealed record TrackingSnapshot(long Sequence, DateTimeOffset Timestamp, IReadOnlyList<TrackedMonster> Monsters)
{
    public static TrackingSnapshot Initial { get; } = new(0, DateTimeOffset.MinValue, []);

    public bool Equals(TrackingSnapshot? other) =>
        other is not null && Sequence == other.Sequence && Timestamp == other.Timestamp && Monsters.SequenceEqual(other.Monsters);

    public override int GetHashCode() => HashCode.Combine(Sequence, Timestamp, Monsters.Count);
}

public sealed class TrackingChangedEventArgs(TrackingSnapshot previous, TrackingSnapshot current) : EventArgs
{
    public TrackingSnapshot Previous { get; } = previous;

    public TrackingSnapshot Current { get; } = current;
}

/// <summary>
/// Module 6 (Monster Tracking Engine): maintains monster identity, position and state over time by fusing the
/// game state's monster list with visual detections.
/// </summary>
public interface IMonsterTracker
{
    TrackingSnapshot Current { get; }

    /// <summary>May be raised on any thread.</summary>
    event EventHandler<TrackingChangedEventArgs>? Changed;

    /// <summary>Incorporates the latest game state and detections now. Thread-safe.</summary>
    TrackingSnapshot Update();
}
