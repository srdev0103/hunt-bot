using System.Globalization;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.Tracking;
using Microsoft.Extensions.Logging;

namespace LineageClassicHunter.Monitoring;

/// <summary>
/// Turns the modules' change events into hunting activity records (spec 5.1: "Logging &amp; Monitoring observes all
/// application modules"). It only reads public snapshots; the modules know nothing about it.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Hunting Engine</b>: lifecycle transitions (start, pause, resume, stop, error, automatic recovery) and the
/// changes of its counters (confirmed kill, probable kill, lost, acquired/switched). A target that is dropped while
/// alive, without any of these, is reported as abandoned with the engine's reason. Kills are never re-detected here.</item>
/// <item><b>Automation Engine</b>: heal and rest key presses (an input sent while executing UseHealing / Rest) and
/// rejected input (status Faulted).</item>
/// <item><b>Game State Provider</b>: game data becoming available or unavailable.</item>
/// </list>
/// </remarks>
internal sealed partial class HuntingActivityObserver : IDisposable
{
    private readonly IActivityLogger _activity;
    private readonly IHuntingEngine _hunting;
    private readonly IAutomationEngine _automation;
    private readonly IGameStateProvider _gameState;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HuntingActivityObserver> _logger;
    private readonly Lock _sync = new();
    private GameStateStatus? _lastGameStatus;
    private bool _started;

    public HuntingActivityObserver(
        IActivityLogger activity,
        IHuntingEngine hunting,
        IAutomationEngine automation,
        IGameStateProvider gameState,
        TimeProvider timeProvider,
        ILogger<HuntingActivityObserver> logger)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(hunting);
        ArgumentNullException.ThrowIfNull(automation);
        ArgumentNullException.ThrowIfNull(gameState);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _activity = activity;
        _hunting = hunting;
        _automation = automation;
        _gameState = gameState;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            _lastGameStatus = _gameState.Current.Status;
            _hunting.Changed += OnHuntingChanged;
            _automation.Changed += OnAutomationChanged;
            _gameState.Changed += OnGameStateChanged;
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (!_started)
            {
                return;
            }

            _started = false;
            _hunting.Changed -= OnHuntingChanged;
            _automation.Changed -= OnAutomationChanged;
            _gameState.Changed -= OnGameStateChanged;
        }
    }

    public void Dispose() => Stop();

    /// <summary>Activity records for one hunting change, in a meaningful order (outcomes before new targets).</summary>
    internal static IEnumerable<ActivityRecord> Describe(HuntingChangedEventArgs e, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(e);
        var previous = e.Previous;
        var current = e.Current;

        foreach (var transition in e.Transitions)
        {
            switch (transition)
            {
                case { From: HuntingState.Idle or HuntingState.Stopped, To: HuntingState.Searching }:
                    yield return new ActivityRecord(now, ActivityKind.SessionStarted, ActivityLevel.Information, "Hunting started.");
                    break;
                case { To: HuntingState.Paused }:
                    yield return new ActivityRecord(now, ActivityKind.SessionPaused, ActivityLevel.Information, "Hunting paused.");
                    break;
                case { From: HuntingState.Paused, To: not HuntingState.Stopped }:
                    yield return new ActivityRecord(now, ActivityKind.SessionResumed, ActivityLevel.Information, "Hunting resumed.");
                    break;
                case { To: HuntingState.Stopped }:
                    yield return new ActivityRecord(now, ActivityKind.SessionStopped, ActivityLevel.Information, $"Hunting stopped: {transition.Reason}");
                    break;
                case { To: HuntingState.Error }:
                    yield return new ActivityRecord(now, ActivityKind.ErrorEntered, ActivityLevel.Warning, $"Hunting error ({current.ErrorKind}): {transition.Reason}");
                    break;
                case { From: HuntingState.Error, To: HuntingState.Searching }:
                    yield return new ActivityRecord(now, ActivityKind.ErrorRecovered, ActivityLevel.Information, transition.Reason);
                    break;
            }
        }

        // Counter changes within the same session (a new session resets the counters).
        if (previous.Statistics.StartedAt is null || previous.Statistics.StartedAt != current.Statistics.StartedAt)
        {
            yield break;
        }

        var before = previous.Statistics;
        var after = current.Statistics;
        var ended = previous.Target;
        var outcome = after.ConfirmedKills > before.ConfirmedKills || after.ProbableKills > before.ProbableKills || after.TargetsLost > before.TargetsLost;
        for (var i = before.ConfirmedKills; i < after.ConfirmedKills; i++)
        {
            yield return Target(now, ActivityKind.ConfirmedKill, ActivityLevel.Information, ended, $"Killed {Name(ended)} (confirmed).");
        }

        for (var i = before.ProbableKills; i < after.ProbableKills; i++)
        {
            yield return Target(now, ActivityKind.ProbableKill, ActivityLevel.Information, ended,
                $"Probably killed {Name(ended)}: it vanished while being attacked (not confirmed).");
        }

        for (var i = before.TargetsLost; i < after.TargetsLost; i++)
        {
            yield return Target(now, ActivityKind.TargetLost, ActivityLevel.Information, ended,
                $"Lost {Name(ended)}: it disappeared without evidence of death.");
        }

        var acquired = after.TargetsAcquired > before.TargetsAcquired && current.Target is not null;
        if (acquired)
        {
            var switched = !outcome && ended is not null && ended.TrackId != current.Target!.TrackId;
            yield return switched
                ? Target(now, ActivityKind.TargetSwitched, ActivityLevel.Information, current.Target, $"Switched from {Name(ended)} to {Name(current.Target)}.")
                : Target(now, ActivityKind.TargetAcquired, ActivityLevel.Information, current.Target, $"Engaged {Name(current.Target)}.");
        }
        else if (!outcome && ended is not null && current.Target is null
            && current.State is not (HuntingState.Stopped or HuntingState.Error or HuntingState.Paused))
        {
            yield return Target(now, ActivityKind.TargetAbandoned, ActivityLevel.Information, ended, $"Gave up {Name(ended)}: {current.Reason}");
        }
    }

    /// <summary>Activity records for one automation change.</summary>
    internal static IEnumerable<ActivityRecord> Describe(AutomationChangedEventArgs e, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Current.InputsSent > e.Previous.InputsSent)
        {
            switch (e.Current.Command?.Action)
            {
                case DecisionAction.UseHealing:
                    yield return new ActivityRecord(now, ActivityKind.HealingUsed, ActivityLevel.Information, $"Healing: {e.Current.LastInput}.");
                    break;
                case DecisionAction.Rest:
                    yield return new ActivityRecord(now, ActivityKind.RestStarted, ActivityLevel.Information, $"Resting: {e.Current.LastInput}.");
                    break;
            }
        }

        if (e.Current.Status == AutomationStatus.Faulted && e.Previous.Status != AutomationStatus.Faulted)
        {
            yield return new ActivityRecord(now, ActivityKind.InputBlocked, ActivityLevel.Warning, $"Input blocked: {e.Current.Detail}");
        }
    }

    /// <summary>A record when visual verification enters or leaves a mismatch; otherwise null.</summary>
    internal static ActivityRecord? DescribeVerification(VisualVerification previous, VisualVerification current, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        var was = previous.Overall == VerificationStatus.Mismatch;
        var isNow = current.Overall == VerificationStatus.Mismatch;
        if (isNow && !was)
        {
            var facts = new[] { ("HP", current.Hp), ("MP", current.Mp), ("alive", current.Alive) }
                .Where(f => f.Item2.Status == VerificationStatus.Mismatch)
                .Select(f => $"{f.Item1}: {f.Item2.Detail}");
            return new ActivityRecord(now, ActivityKind.VerificationMismatch, ActivityLevel.Warning,
                $"Memory and screen disagree ({string.Join("; ", facts)}); a memory offset may be wrong.");
        }

        return was && !isNow
            ? new ActivityRecord(now, ActivityKind.VerificationRestored, ActivityLevel.Information, "Memory and screen agree again.")
            : null;
    }

    private static ActivityRecord Target(DateTimeOffset now, ActivityKind kind, ActivityLevel level, TrackedMonster? target, string message) =>
        new(now, kind, level, message, target?.TrackId, target?.Name);

    private static string Name(TrackedMonster? target) => target is null
        ? "the target"
        : string.Create(CultureInfo.InvariantCulture, $"{target.Name ?? "monster"} #{target.TrackId}");

    private void OnHuntingChanged(object? sender, HuntingChangedEventArgs e) =>
        Publish(() => Describe(e, _timeProvider.GetUtcNow()));

    private void OnAutomationChanged(object? sender, AutomationChangedEventArgs e) =>
        Publish(() => Describe(e, _timeProvider.GetUtcNow()));

    private void OnGameStateChanged(object? sender, GameStateChangedEventArgs e) =>
        Publish(() =>
        {
            ActivityRecord? record = null;
            lock (_sync)
            {
                var previous = _lastGameStatus;
                _lastGameStatus = e.Current.Status;
                var now = _timeProvider.GetUtcNow();
                if (previous == GameStateStatus.Unavailable && e.Current.Status != GameStateStatus.Unavailable)
                {
                    record = new ActivityRecord(now, ActivityKind.GameConnected, ActivityLevel.Information, $"Game data available ({e.Current.Status}).");
                }
                else if (previous is not null and not GameStateStatus.Unavailable && e.Current.Status == GameStateStatus.Unavailable)
                {
                    record = new ActivityRecord(now, ActivityKind.GameDisconnected, ActivityLevel.Warning, "Game data unavailable.");
                }
            }

            var verification = DescribeVerification(e.Previous.Verification, e.Current.Verification, _timeProvider.GetUtcNow());
            return new[] { record, verification }.OfType<ActivityRecord>().ToArray();
        });

    /// <summary>Records the activities; a failure here must never disturb the module that raised the event.</summary>
    private void Publish(Func<IEnumerable<ActivityRecord>> describe)
    {
        try
        {
            foreach (var record in describe())
            {
                _activity.Record(record);
            }
        }
        catch (Exception ex)
        {
            LogObserverFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Recording hunting activity failed")]
    private partial void LogObserverFailed(Exception exception);
}
