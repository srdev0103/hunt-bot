using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;

namespace LineageClassicHunter.Abstractions.Detection;

/// <summary>Status of visual monster detection.</summary>
public enum DetectionStatus
{
    Unknown = 0,

    /// <summary>Disabled in configuration.</summary>
    Disabled,

    /// <summary>No usable templates (none configured, or files missing or invalid).</summary>
    NotConfigured,

    /// <summary>No game window to capture (no process, minimized, or not in the foreground when required).</summary>
    NoWindow,

    /// <summary>Screen capture failed.</summary>
    CaptureFailed,

    /// <summary>A frame was analysed.</summary>
    Ok,

    Error,
}

/// <summary>One monster found on screen.</summary>
/// <param name="Label">Template label (usually the monster name).</param>
/// <param name="Bounds">Bounding box in game client-area pixels.</param>
/// <param name="Confidence">Match score 0..1 (normalized correlation).</param>
/// <param name="EstimatedPosition">World position estimated from the screen position and the player position; null when the player position is unknown.</param>
public sealed record MonsterDetection(string Label, ScreenRectangle Bounds, double Confidence, WorldPosition? EstimatedPosition);

/// <summary>Result of the latest detection pass.</summary>
public sealed record DetectionSnapshot(
    DetectionStatus Status,
    long FrameNumber,
    DateTimeOffset Timestamp,
    IReadOnlyList<MonsterDetection> Detections,
    TimeSpan ProcessingTime,
    string? Detail)
{
    public static DetectionSnapshot Initial { get; } = new(DetectionStatus.Unknown, 0, DateTimeOffset.MinValue, [], TimeSpan.Zero, null);

    public bool Equals(DetectionSnapshot? other) =>
        other is not null && Status == other.Status && FrameNumber == other.FrameNumber && Timestamp == other.Timestamp
        && ProcessingTime == other.ProcessingTime && Detail == other.Detail && Detections.SequenceEqual(other.Detections);

    public override int GetHashCode() => HashCode.Combine(Status, FrameNumber, Timestamp, Detections.Count);
}

/// <summary>Raised after every detection pass whose result differs from the previous one.</summary>
public sealed class DetectionChangedEventArgs(DetectionSnapshot previous, DetectionSnapshot current) : EventArgs
{
    public DetectionSnapshot Previous { get; } = previous;

    public DetectionSnapshot Current { get; } = current;
}

/// <summary>
/// Module 5 (Detection Engine): visual monster detection, identification and position estimation using
/// OpenCV (traditional, deterministic computer vision). Supplementary to memory-based game state.
/// </summary>
public interface IMonsterDetector
{
    DetectionSnapshot Current { get; }

    /// <summary>May be raised on any thread.</summary>
    event EventHandler<DetectionChangedEventArgs>? Changed;

    /// <summary>Captures the game window and runs detection now. Thread-safe; never throws for capture or vision errors.</summary>
    DetectionSnapshot Detect();
}
