using LineageClassicHunter.Abstractions.Hunting;

namespace LineageClassicHunter.Abstractions.Monitoring;

/// <summary>Derived statistics of one hunting session.</summary>
/// <param name="StartedAt">Session start; null before the first session.</param>
/// <param name="EndedAt">Session end (stop); null while it runs.</param>
/// <param name="ActiveTime">Hunting time (pauses and errors excluded), from the Hunting Engine.</param>
/// <param name="PausedTime">Time spent paused.</param>
/// <param name="ConfirmedKills">Confirmed kills.</param>
/// <param name="ProbableKills">Probable kills (never included in <paramref name="ConfirmedKills"/>).</param>
/// <param name="TargetsLost">Targets lost without evidence of death.</param>
/// <param name="TargetsAcquired">Targets engaged.</param>
/// <param name="TargetsAbandoned">Targets left while still alive (stuck, leash, switched away from, no longer eligible); the engine's count.</param>
/// <param name="AverageTimeToKill">Average time from engaging a target to its (confirmed or probable) kill.</param>
/// <param name="HealingUses">Healing key presses.</param>
/// <param name="Rests">Rest key presses.</param>
/// <param name="ErrorsByKind">Times the hunt entered Error, per cause.</param>
/// <param name="AutomaticRecoveries">Automatic recovery attempts.</param>
public sealed record HuntingStatisticsReport(
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    TimeSpan ActiveTime,
    TimeSpan PausedTime,
    int ConfirmedKills,
    int ProbableKills,
    int TargetsLost,
    int TargetsAcquired,
    int TargetsAbandoned,
    TimeSpan? AverageTimeToKill,
    int HealingUses,
    int Rests,
    IReadOnlyDictionary<HuntingErrorKind, int> ErrorsByKind,
    int AutomaticRecoveries)
{
    public static HuntingStatisticsReport Empty { get; } =
        new(null, null, TimeSpan.Zero, TimeSpan.Zero, 0, 0, 0, 0, 0, null, 0, 0, new Dictionary<HuntingErrorKind, int>(), 0);

    /// <summary>Confirmed plus probable kills (an estimate; shown separately).</summary>
    public int EstimatedKills => ConfirmedKills + ProbableKills;

    /// <summary>Confirmed kills per active hour; null until there is active time.</summary>
    public double? ConfirmedKillsPerHour => PerHour(ConfirmedKills);

    /// <summary>Estimated kills per active hour; null until there is active time.</summary>
    public double? EstimatedKillsPerHour => PerHour(EstimatedKills);

    private double? PerHour(int count) => ActiveTime > TimeSpan.Zero ? count / ActiveTime.TotalHours : null;
}

/// <summary>
/// Module 10 (Logging &amp; Monitoring), Hunting Statistics: derives session statistics (rates, time to kill, healing,
/// errors, session history) from the Hunting Engine's counters and the activity records. It never re-detects kills: the
/// counts are the Hunting Engine's.
/// </summary>
public interface IHuntingStatisticsMonitor
{
    /// <summary>The current (or last) session, computed now.</summary>
    HuntingStatisticsReport Current { get; }

    /// <summary>Completed sessions since start, oldest first (bounded).</summary>
    IReadOnlyList<HuntingStatisticsReport> History { get; }

    /// <summary>Raised when the statistics changed. May be raised on any thread.</summary>
    event EventHandler? Changed;
}
