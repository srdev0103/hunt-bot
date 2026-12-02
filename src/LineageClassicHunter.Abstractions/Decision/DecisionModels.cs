using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Tracking;

using GameStateModel = LineageClassicHunter.Abstractions.GameState.GameState;

namespace LineageClassicHunter.Abstractions.Decision;

/// <summary>The action the rule-based engine recommends. Execution belongs to the Automation Engine (Phase 8).</summary>
public enum DecisionAction
{
    /// <summary>Nothing sensible to do (no game data, player dead).</summary>
    Wait = 0,

    /// <summary>Recover HP/MP while not engaged.</summary>
    Rest,

    /// <summary>Use a healing item or skill now.</summary>
    UseHealing,

    /// <summary>No valid target: look for monsters.</summary>
    Search,

    /// <summary>Move towards the target (out of attack range).</summary>
    Approach,

    /// <summary>Attack the target (within attack range).</summary>
    Attack,
}

/// <summary>How the target changed in this decision.</summary>
public enum TargetChange
{
    None = 0,
    Acquired,
    Kept,
    Switched,
    Lost,
}

/// <summary>The engaged target and the progress information used to detect a stuck fight.</summary>
/// <remarks>
/// Progress is measured against a <b>baseline</b>: the target's HP and distance at the last moment progress was made.
/// The baseline changes only when progress is made (HP fell below it, or the distance shrank by at least
/// <c>ProgressDistance</c>), so slow but steady progress accumulates instead of being lost tick by tick, and a target
/// that only moves back and forth or regenerates does not count as progress.
/// </remarks>
/// <param name="TrackId">Tracked monster ID.</param>
/// <param name="AcquiredAt">When it was selected.</param>
/// <param name="BaselineHpRatio">Target HP at the last progress (or its first known HP), if known.</param>
/// <param name="BaselineDistance">Distance at the last progress.</param>
/// <param name="LastProgressAt">Last time progress was made (or the target's HP first became known).</param>
/// <param name="LastInRangeAt">
/// Last time the target was within attack range. When a target steps out of range, the approach gets a fresh
/// stuck window from this moment, so a long fight is not abandoned the instant the monster steps back.
/// </param>
public sealed record TargetLock(
    long TrackId,
    DateTimeOffset AcquiredAt,
    double? BaselineHpRatio,
    double BaselineDistance,
    DateTimeOffset LastProgressAt,
    DateTimeOffset? LastInRangeAt = null);

/// <summary>
/// Everything the engine remembers between decisions. Passed in and returned explicitly, so every decision is a pure
/// function of its inputs (reproducible and testable).
/// </summary>
public sealed record DecisionMemory(
    TargetLock? Target,
    IReadOnlyDictionary<long, DateTimeOffset> IgnoredUntil,
    DateTimeOffset? LastHealingAt,
    bool IsResting)
{
    public static DecisionMemory Empty { get; } = new(null, new Dictionary<long, DateTimeOffset>(), null, false);

    public bool Equals(DecisionMemory? other) =>
        other is not null && Target == other.Target && LastHealingAt == other.LastHealingAt && IsResting == other.IsResting
        && IgnoredUntil.Count == other.IgnoredUntil.Count
        && IgnoredUntil.All(kv => other.IgnoredUntil.TryGetValue(kv.Key, out var until) && until == kv.Value);

    public override int GetHashCode() => HashCode.Combine(Target, LastHealingAt, IsResting, IgnoredUntil.Count);
}

/// <summary>How one monster was judged (for transparency and debugging).</summary>
/// <param name="TrackId">Tracked monster ID.</param>
/// <param name="Name">Monster name.</param>
/// <param name="Distance">Distance from the player, when on the same map.</param>
/// <param name="Score">Priority score, for eligible candidates.</param>
/// <param name="IsEligible">Whether it passed validation.</param>
/// <param name="RejectionReason">Why it was rejected.</param>
public sealed record CandidateEvaluation(long TrackId, string? Name, double? Distance, double? Score, bool IsEligible, string? RejectionReason);

/// <summary>Input to target selection.</summary>
public sealed record TargetSelectionContext(
    WorldPosition PlayerPosition,
    IReadOnlyList<TrackedMonster> Monsters,
    TargetLock? CurrentTarget,
    IReadOnlyDictionary<long, DateTimeOffset> IgnoredUntil,
    DateTimeOffset Now);

/// <summary>Result of target selection.</summary>
public sealed record TargetSelection(
    TrackedMonster? Target,
    double? Distance,
    TargetLock? NextLock,
    TargetChange Change,
    string Reason,
    IReadOnlyList<CandidateEvaluation> Candidates,
    IReadOnlyDictionary<long, DateTimeOffset> NextIgnoredUntil);

/// <summary>
/// Module 7 (Decision Engine): rule-based target selection, priority rules, distance evaluation, target switching
/// and selection validation. Deterministic; no AI / ML.
/// </summary>
public interface ITargetSelector
{
    TargetSelection Select(TargetSelectionContext context);
}

/// <summary>Input to a decision.</summary>
public sealed record DecisionContext(GameStateModel State, TrackingSnapshot Tracking, DecisionMemory Memory, DateTimeOffset Now);

/// <summary>A decision: the recommended action, its target, the reason, and the memory for the next decision.</summary>
public sealed record DecisionResult(
    DecisionAction Action,
    TrackedMonster? Target,
    double? TargetDistance,
    TargetChange TargetChange,
    string Reason,
    IReadOnlyList<CandidateEvaluation> Candidates,
    DecisionMemory NextMemory);

/// <summary>
/// Module 7 (Decision Engine): determines the next action from the game state and tracked monsters using
/// prioritised rules (healing → resting → attack/approach → search). Pure: the same context always gives the same result.
/// </summary>
public interface IDecisionEngine
{
    DecisionResult Decide(DecisionContext context);
}

/// <summary>The advisor's latest recommendation.</summary>
public sealed record DecisionSnapshot(long Sequence, DateTimeOffset Timestamp, DecisionResult? Result)
{
    public static DecisionSnapshot Initial { get; } = new(0, DateTimeOffset.MinValue, null);
}

public sealed class DecisionChangedEventArgs(DecisionSnapshot previous, DecisionSnapshot current) : EventArgs
{
    public DecisionSnapshot Previous { get; } = previous;

    public DecisionSnapshot Current { get; } = current;
}

/// <summary>
/// Advisory, read-only view of the decision engine: re-evaluates whenever the game state or tracking changes and
/// publishes the recommended action. It never executes anything; the Hunting Engine (Phase 7) drives real decisions.
/// </summary>
public interface IDecisionAdvisor
{
    DecisionSnapshot Current { get; }

    /// <summary>May be raised on any thread.</summary>
    event EventHandler<DecisionChangedEventArgs>? Changed;

    /// <summary>Evaluates now with the latest inputs. Thread-safe.</summary>
    DecisionSnapshot Evaluate();
}
