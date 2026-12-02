using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.Tracking;

namespace LineageClassicHunter.Abstractions.Hunting;

/// <summary>Why the engine is in the <see cref="HuntingState.Error"/> state.</summary>
public enum HuntingErrorKind
{
    None = 0,

    /// <summary>The game state was unavailable longer than the grace period. Recovered automatically when the game is back.</summary>
    GameUnavailable,

    /// <summary>The player died. Requires the user (Stop, then Start).</summary>
    PlayerDead,

    /// <summary>An unexpected internal failure. Retried automatically a limited number of times.</summary>
    Fault,
}

/// <summary>One validated state transition.</summary>
public sealed record HuntingTransition(HuntingState From, HuntingState To, string Reason, DateTimeOffset At);

/// <summary>Whether a command is an action to perform or an order to stop all input.</summary>
public enum HuntingCommandKind
{
    /// <summary>Perform <see cref="HuntingCommand.Action"/>.</summary>
    Execute = 0,

    /// <summary>Stop and cancel all input immediately (pause, stop, error).</summary>
    Halt,
}

/// <summary>An instruction for the Automation Engine (Phase 8), which executes it.</summary>
/// <param name="Kind">Execute or Halt.</param>
/// <param name="Action">The action to execute.</param>
/// <param name="Target">The target, for Attack and Approach.</param>
/// <param name="Reason">Why.</param>
/// <param name="IssuedAt">When it was issued.</param>
/// <param name="Sequence">
/// The <see cref="HuntingSnapshot.Sequence"/> that issued it (0 = unknown). Events are raised after the engine's lock is
/// released, so they can arrive out of order; a consumer ignores a command older than one it already has (D64).
/// </param>
public sealed record HuntingCommand(HuntingCommandKind Kind, DecisionAction Action, TrackedMonster? Target, string Reason, DateTimeOffset IssuedAt, long Sequence = 0);

/// <summary>Statistics of the current or last hunting session.</summary>
/// <remarks>
/// Every engagement that ends during the hunt is counted in exactly one of <see cref="ConfirmedKills"/>,
/// <see cref="ProbableKills"/>, <see cref="TargetsLost"/> (died or disappeared) or <see cref="TargetsAbandoned"/> (left
/// while still alive and tracked). So <see cref="TargetsAcquired"/> = the four counters + the current target, plus
/// engagements cut short by Stop, an error or an automatic recovery (which are not outcomes of the fight).
/// </remarks>
/// <param name="StartedAt">When the session was started.</param>
/// <param name="ConfirmedKills">Targets confirmed dead while being attacked (seen dead, or with HP 0).</param>
/// <param name="TargetsAcquired">Targets engaged.</param>
/// <param name="AccumulatedActiveTime">Active time of completed stretches (not counting pauses or errors).</param>
/// <param name="ActiveSince">Start of the current active stretch, if active now.</param>
/// <param name="ProbableKills">
/// Targets that vanished while being attacked, with the game state available and no contrary HP evidence (last known HP
/// unknown or low). Likely killed but not confirmed; never included in <see cref="ConfirmedKills"/>.
/// </param>
/// <param name="TargetsLost">Targets that disappeared without sufficient evidence of death.</param>
/// <param name="TargetsAbandoned">
/// Targets the Decision Engine left while they were still alive and tracked: stuck (no progress), beyond the leash,
/// outscored by another target (a switch), or no longer eligible.
/// </param>
public sealed record HuntingStatistics(
    DateTimeOffset? StartedAt,
    int ConfirmedKills,
    int TargetsAcquired,
    TimeSpan AccumulatedActiveTime,
    DateTimeOffset? ActiveSince,
    int ProbableKills = 0,
    int TargetsLost = 0,
    int TargetsAbandoned = 0)
{
    public static HuntingStatistics Empty { get; } = new(null, 0, 0, TimeSpan.Zero, null);

    /// <summary>Confirmed plus probable kills: an estimate shown separately, never stored or counted as confirmed.</summary>
    public int EstimatedKills => ConfirmedKills + ProbableKills;

    /// <summary>Total active hunting time at <paramref name="now"/>.</summary>
    public TimeSpan ActiveTimeAt(DateTimeOffset now) =>
        AccumulatedActiveTime + (ActiveSince is { } since && now > since ? now - since : TimeSpan.Zero);
}

/// <summary>Immutable view of the hunting engine.</summary>
/// <param name="Sequence">Increments with every published change.</param>
/// <param name="Timestamp">When this snapshot was produced.</param>
/// <param name="State">Current state.</param>
/// <param name="ResumeState">The active state to return to on Resume (when Paused).</param>
/// <param name="Target">The engaged target, if any.</param>
/// <param name="LastCommand">The latest command issued.</param>
/// <param name="Reason">Why the engine is in this state / doing this.</param>
/// <param name="ErrorKind">Cause, when in Error.</param>
/// <param name="Statistics">Session statistics.</param>
public sealed record HuntingSnapshot(
    long Sequence,
    DateTimeOffset Timestamp,
    HuntingState State,
    HuntingState? ResumeState,
    TrackedMonster? Target,
    HuntingCommand? LastCommand,
    string Reason,
    HuntingErrorKind ErrorKind,
    HuntingStatistics Statistics)
{
    public static HuntingSnapshot Initial { get; } =
        new(0, DateTimeOffset.MinValue, HuntingState.Idle, null, null, null, "Not started.", HuntingErrorKind.None, HuntingStatistics.Empty);

    /// <summary>Searching, Targeting, Attacking or Recovery.</summary>
    public bool IsActive => State is HuntingState.Searching or HuntingState.Targeting or HuntingState.Attacking or HuntingState.Recovery;
}

/// <summary>Result of a lifecycle command. Rejected commands change nothing.</summary>
public sealed record HuntingCommandResult(bool Accepted, string Message)
{
    public static HuntingCommandResult Ok(string message) => new(true, message);

    public static HuntingCommandResult Rejected(string message) => new(false, message);
}

public sealed class HuntingChangedEventArgs(HuntingSnapshot previous, HuntingSnapshot current, IReadOnlyList<HuntingTransition> transitions) : EventArgs
{
    public HuntingSnapshot Previous { get; } = previous;

    public HuntingSnapshot Current { get; } = current;

    /// <summary>Transitions made since <see cref="Previous"/> (possibly several in one step, e.g. Searching → Targeting → Attacking).</summary>
    public IReadOnlyList<HuntingTransition> Transitions { get; } = transitions;
}

public sealed class HuntingCommandEventArgs(HuntingCommand command) : EventArgs
{
    public HuntingCommand Command { get; } = command;
}

/// <summary>
/// Module 8 (Hunting Engine): owns the hunting state machine (<see cref="HuntingState"/>), validates every transition,
/// manages the hunting lifecycle (start / pause / resume / stop), coordinates behaviour by running the decision engine,
/// and recovers from errors.
/// </summary>
public interface IHuntingEngine
{
    HuntingSnapshot Current { get; }

    /// <summary>Raised after every state or content change. May be raised on any thread.</summary>
    event EventHandler<HuntingChangedEventArgs>? Changed;

    /// <summary>Raised when a new command for the Automation Engine is issued. May be raised on any thread.</summary>
    event EventHandler<HuntingCommandEventArgs>? CommandIssued;

    /// <summary>Starts a new session (from Idle or Stopped).</summary>
    HuntingCommandResult Start();

    /// <summary>Suspends an active session, preserving what is needed to resume.</summary>
    HuntingCommandResult Pause();

    /// <summary>Returns to the state that was active before Pause.</summary>
    HuntingCommandResult Resume();

    /// <summary>Ends the session, halts all input and releases the decision loop.</summary>
    Task<HuntingCommandResult> StopAsync(CancellationToken cancellationToken = default);
}
