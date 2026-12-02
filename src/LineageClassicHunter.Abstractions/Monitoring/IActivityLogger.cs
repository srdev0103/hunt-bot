namespace LineageClassicHunter.Abstractions.Monitoring;

/// <summary>Kind of a hunting-domain activity.</summary>
public enum ActivityKind
{
    SessionStarted = 0,
    SessionPaused,
    SessionResumed,
    SessionStopped,

    /// <summary>A new target was engaged (none was engaged before).</summary>
    TargetAcquired,

    /// <summary>The hunt moved from one target to another.</summary>
    TargetSwitched,

    /// <summary>The engaged target was given up while still alive and tracked (stuck, out of range, resting, ...).</summary>
    TargetAbandoned,

    /// <summary>The engaged target disappeared without sufficient evidence of death (<c>HuntingStatistics.TargetsLost</c>).</summary>
    TargetLost,

    /// <summary>The engaged target was confirmed dead (<c>HuntingStatistics.ConfirmedKills</c>).</summary>
    ConfirmedKill,

    /// <summary>The engaged target vanished while attacked, not confirmed (<c>HuntingStatistics.ProbableKills</c>).</summary>
    ProbableKill,

    /// <summary>The healing key was pressed.</summary>
    HealingUsed,

    /// <summary>The rest key was pressed.</summary>
    RestStarted,

    /// <summary>The hunt entered the Error state.</summary>
    ErrorEntered,

    /// <summary>An automatic recovery attempt left the Error state.</summary>
    ErrorRecovered,

    /// <summary>Windows rejected input (automation faulted).</summary>
    InputBlocked,

    /// <summary>Game data became available.</summary>
    GameConnected,

    /// <summary>Game data became unavailable.</summary>
    GameDisconnected,

    /// <summary>Visual verification found memory and screen persistently disagreeing (e.g. a wrong memory offset).</summary>
    VerificationMismatch,

    /// <summary>Memory and screen agree again after a mismatch.</summary>
    VerificationRestored,
}

/// <summary>One hunting-domain activity (Module 10).</summary>
/// <param name="Timestamp">When it happened.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Level">Severity, also used for the log.</param>
/// <param name="Message">User-facing text.</param>
/// <param name="TargetTrackId">The tracked monster concerned, if any.</param>
/// <param name="TargetName">Its name, if known.</param>
public sealed record ActivityRecord(
    DateTimeOffset Timestamp,
    ActivityKind Kind,
    ActivityLevel Level,
    string Message,
    long? TargetTrackId = null,
    string? TargetName = null);

/// <summary>
/// Module 10 (Logging &amp; Monitoring): records hunting-domain activity (sessions, targets, kills, healing, errors) as
/// typed records. Every record is also written to the application log, so it appears in the log file and the dashboard's
/// activity log; the typed records feed hunting statistics.
/// </summary>
/// <remarks>
/// The records are produced by Module 10 observing the modules' events (spec 5.1: "Logging &amp; Monitoring observes all
/// application modules"); modules do not have to call it. Thread-safe.
/// </remarks>
public interface IActivityLogger
{
    /// <summary>Maximum number of records retained.</summary>
    int Capacity { get; }

    /// <summary>Records an activity: logs it and keeps it in the bounded list.</summary>
    void Record(ActivityRecord record);

    /// <summary>Retained records, oldest first.</summary>
    IReadOnlyList<ActivityRecord> GetRecent();

    /// <summary>Raised after a record is added. May be raised on any thread.</summary>
    event EventHandler<ActivityRecord>? Recorded;
}
