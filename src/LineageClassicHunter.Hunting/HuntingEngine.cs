using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Hunting.Configuration;
using LineageClassicHunter.Infrastructure.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Hunting;

/// <summary>
/// Default <see cref="IHuntingEngine"/>: the hunting state machine.
/// </summary>
/// <remarks>
/// <para><b>Lifecycle</b>: Start (Idle/Stopped → Searching), Pause (active → Paused, remembering the state),
/// Resume (Paused → that state), Stop (→ Stopped, halting input). Invalid commands are rejected and change nothing.</para>
/// <para><b>Behaviour coordination</b>: while active, every tick runs the decision engine (which owns no state; this
/// engine keeps its <see cref="DecisionMemory"/>) and maps the action onto a state:
/// UseHealing/Rest → Recovery, Search → Searching, Approach → Targeting, Attack → Attacking. A kill of the engaged
/// target (it died or vanished while being attacked) leads to a short post-kill Recovery. Every move follows the
/// permitted transitions; multi-step moves (Searching → Targeting → Attacking) are made one validated step at a time.</para>
/// <para><b>Error recovery</b>: game state unavailable beyond the grace period, player death, or an internal fault →
/// Error (with Halt). Unavailability and faults are retried automatically, a limited number of times; death needs the user.</para>
/// </remarks>
internal sealed partial class HuntingEngine : IHuntingEngine, IDisposable
{
    private readonly IGameStateProvider _gameState;
    private readonly IMonsterTracker _tracker;
    private readonly IDecisionEngine _decisions;
    private readonly HuntingSettings _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HuntingEngine> _logger;
    private readonly PollingWorker? _worker;
    private readonly Lock _sync = new();

    private HuntingSnapshot _current = HuntingSnapshot.Initial;
    private DecisionMemory _memory = DecisionMemory.Empty;
    private DateTimeOffset? _unavailableSince;
    private DateTimeOffset _errorAt;
    private int _recoveryAttempts;
    private DateTimeOffset? _postKillUntil;

    // Evidence for classifying how an engagement ended (see EngagementOutcomes).
    private TrackedMonster? _lastSeenTarget;
    private bool _stateAvailableLastTick;

    public HuntingEngine(
        IGameStateProvider gameState,
        IMonsterTracker tracker,
        IDecisionEngine decisions,
        IOptions<HuntingSettings> settings,
        TimeProvider timeProvider,
        ILogger<HuntingEngine> logger)
        : this(gameState, tracker, decisions, settings, timeProvider, logger, enableWorker: true)
    {
    }

    /// <summary>Test constructor: with <c>enableWorker: false</c>, tests drive <see cref="Tick"/> manually.</summary>
    internal HuntingEngine(
        IGameStateProvider gameState,
        IMonsterTracker tracker,
        IDecisionEngine decisions,
        IOptions<HuntingSettings> settings,
        TimeProvider timeProvider,
        ILogger<HuntingEngine> logger,
        bool enableWorker)
    {
        ArgumentNullException.ThrowIfNull(gameState);
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(decisions);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _gameState = gameState;
        _tracker = tracker;
        _decisions = decisions;
        _settings = settings.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _worker = enableWorker ? new PollingWorker("Hunting", _settings.TickInterval, Tick, timeProvider, logger) : null;
    }

    public HuntingSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event EventHandler<HuntingChangedEventArgs>? Changed;

    public event EventHandler<HuntingCommandEventArgs>? CommandIssued;

    public HuntingCommandResult Start()
    {
        Published? published;
        lock (_sync)
        {
            if (_current.State is not (HuntingState.Idle or HuntingState.Stopped))
            {
                return Reject($"Cannot start while {_current.State}{(_current.State == HuntingState.Paused ? "; use Resume" : string.Empty)}.");
            }

            _memory = DecisionMemory.Empty;
            _unavailableSince = null;
            _postKillUntil = null;
            _recoveryAttempts = 0;
            ResetEngagementEvidence();

            var now = _timeProvider.GetUtcNow();
            var draft = new Draft(_current, now)
            {
                Statistics = HuntingStatistics.Empty with { StartedAt = now },
                Target = null,
                ResumeState = null,
            };
            MoveTo(draft, HuntingState.Searching, "Hunting started.");
            published = Commit(draft);
        }

        Publish(published);
        if (_worker is { IsRunning: false })
        {
            _worker.Start();
        }

        return HuntingCommandResult.Ok("Hunting started.");
    }

    public HuntingCommandResult Pause()
    {
        Published? published;
        lock (_sync)
        {
            if (!_current.IsActive)
            {
                return Reject($"Only an active hunt can be paused (current state: {_current.State}).");
            }

            var draft = new Draft(_current, _timeProvider.GetUtcNow()) { ResumeState = _current.State };
            MoveTo(draft, HuntingState.Paused, "Paused by the user.");
            Issue(draft, HuntingCommandKind.Halt, DecisionAction.Wait, null, "Paused.");
            published = Commit(draft);
        }

        Publish(published);
        return HuntingCommandResult.Ok("Paused.");
    }

    public HuntingCommandResult Resume()
    {
        Published? published;
        lock (_sync)
        {
            if (_current.State != HuntingState.Paused)
            {
                return Reject($"Only a paused hunt can be resumed (current state: {_current.State}).");
            }

            var draft = new Draft(_current, _timeProvider.GetUtcNow()) { ResumeState = null };
            MoveTo(draft, _current.ResumeState ?? HuntingState.Searching, "Resumed by the user.");
            _unavailableSince = null;
            _stateAvailableLastTick = false; // Unknown after a pause: a target gone meanwhile is not claimed as a kill.
            published = Commit(draft);
        }

        Publish(published);
        Tick(); // Re-evaluate immediately: the world changed while paused.
        return HuntingCommandResult.Ok("Resumed.");
    }

    public async Task<HuntingCommandResult> StopAsync(CancellationToken cancellationToken = default)
    {
        Published? published;
        lock (_sync)
        {
            if (_current.State is HuntingState.Idle or HuntingState.Stopped)
            {
                return Reject("Hunting is not running.");
            }

            var draft = new Draft(_current, _timeProvider.GetUtcNow()) { ResumeState = null, Target = null };
            MoveTo(draft, HuntingState.Stopped, "Stopped by the user.");
            Issue(draft, HuntingCommandKind.Halt, DecisionAction.Wait, null, "Stopped.");
            _memory = DecisionMemory.Empty;
            ResetEngagementEvidence();
            published = Commit(draft);
        }

        Publish(published);
        if (_worker is not null)
        {
            await _worker.StopAsync(cancellationToken).ConfigureAwait(false);
        }

        return HuntingCommandResult.Ok("Stopped.");
    }

    /// <summary>One decision step (called by the worker; tests call it directly).</summary>
    internal void Tick()
    {
        Published? published;
        bool stopped;
        lock (_sync)
        {
            if (!_current.IsActive && _current.State != HuntingState.Error)
            {
                return;
            }

            var draft = new Draft(_current, _timeProvider.GetUtcNow());
            try
            {
                if (draft.State == HuntingState.Error)
                {
                    TryRecover(draft);
                }
                else
                {
                    Step(draft);
                }
            }
            catch (Exception ex) when (HuntingTransitions.IsActive(draft.State))
            {
                LogFault(ex);
                EnterError(draft, HuntingErrorKind.Fault, $"Internal error: {ex.Message}");
            }

            published = Commit(draft);
            stopped = draft.State == HuntingState.Stopped;
        }

        Publish(published);
        if (stopped && _worker is not null)
        {
            _ = _worker.StopAsync(); // Recovery gave up; release the loop (we are on it, so do not wait).
        }
    }

    /// <summary>The decision loop's timings (Module 10 performance monitoring).</summary>
    internal OperationMetrics WorkerMetrics => _worker?.Metrics ?? OperationMetrics.Empty;

    public void Dispose() => _worker?.Dispose();

    private void Step(Draft draft)
    {
        var now = draft.Now;
        var state = _gameState.Current;
        var tracking = _tracker.Current;

        // How the engagement ended, if it did: confirmed kill, probable kill, or lost (counted exclusively).
        var stateAvailable = state.Status != GameStateStatus.Unavailable;
        string? killed = null;
        var engagedId = _memory.Target?.TrackId;
        var outcome = EngagementOutcomes.Classify(
            draft.State, engagedId, tracking, _lastSeenTarget, stateAvailable, _stateAvailableLastTick, _settings.VanishedKillMaxHpRatio);
        if (outcome != EngagementOutcome.None)
        {
            var name = tracking.Monsters.FirstOrDefault(m => m.TrackId == engagedId)?.Name ?? _lastSeenTarget?.Name ?? draft.Target?.Name ?? "target";
            switch (outcome)
            {
                case EngagementOutcome.ConfirmedKill:
                    draft.Statistics = draft.Statistics with { ConfirmedKills = draft.Statistics.ConfirmedKills + 1 };
                    killed = $"Killed {name}.";
                    break;
                case EngagementOutcome.ProbableKill:
                    draft.Statistics = draft.Statistics with { ProbableKills = draft.Statistics.ProbableKills + 1 };
                    killed = $"Probably killed {name} (it vanished while being attacked).";
                    break;
                default:
                    draft.Statistics = draft.Statistics with { TargetsLost = draft.Statistics.TargetsLost + 1 };
                    break;
            }

            if (killed is not null)
            {
                _postKillUntil = now.AddSeconds(_settings.PostKillRecoverySeconds);
            }

            LogEngagementEnded(name, engagedId!.Value, OutcomeText(outcome));
        }

        var decision = _decisions.Decide(new DecisionContext(state, tracking, _memory, now));
        _memory = decision.NextMemory;
        if (outcome == EngagementOutcome.None && engagedId is { } leftId && _memory.Target?.TrackId != leftId)
        {
            // The decision left a target that is still alive and tracked (stuck, leash, outscored, no longer eligible).
            draft.Statistics = draft.Statistics with { TargetsAbandoned = draft.Statistics.TargetsAbandoned + 1 };
            var leftName = tracking.Monsters.FirstOrDefault(m => m.TrackId == leftId)?.Name ?? _lastSeenTarget?.Name ?? "target";
            LogEngagementEnded(leftName, leftId, $"abandoned while alive ({decision.Reason})");
        }

        _lastSeenTarget = _memory.Target is { } engagedNow ? tracking.Monsters.FirstOrDefault(m => m.TrackId == engagedNow.TrackId) : null;
        _stateAvailableLastTick = stateAvailable;
        draft.Target = decision.Target;
        if (decision.TargetChange is TargetChange.Acquired or TargetChange.Switched)
        {
            draft.Statistics = draft.Statistics with { TargetsAcquired = draft.Statistics.TargetsAcquired + 1 };
        }

        if (decision.Action == DecisionAction.Wait)
        {
            if (state.Status != GameStateStatus.Unavailable && state.Player.IsAlive == false)
            {
                EnterError(draft, HuntingErrorKind.PlayerDead, "The player died.");
                return;
            }

            _unavailableSince ??= now;
            if ((now - _unavailableSince.Value).TotalSeconds >= _settings.GameUnavailableGraceSeconds)
            {
                EnterError(draft, HuntingErrorKind.GameUnavailable, decision.Reason);
                return;
            }

            draft.Reason = $"Waiting: {decision.Reason}";
            Issue(draft, HuntingCommandKind.Execute, DecisionAction.Wait, null, draft.Reason);
            return;
        }

        _unavailableSince = null;

        var desired = decision.Action switch
        {
            DecisionAction.UseHealing or DecisionAction.Rest => HuntingState.Recovery,
            DecisionAction.Approach => HuntingState.Targeting,
            DecisionAction.Attack => HuntingState.Attacking,
            _ => HuntingState.Searching,
        };
        var action = decision.Action;
        var reason = decision.Reason;

        if (killed is not null || (_postKillUntil is { } until && now < until))
        {
            desired = HuntingState.Recovery;
            if (action != DecisionAction.UseHealing)
            {
                action = DecisionAction.Wait;
                reason = killed is not null ? $"{killed} Post-kill recovery." : "Post-kill recovery.";
            }
        }

        MoveVia(draft, desired, reason);
        if (desired == HuntingState.Attacking)
        {
            _recoveryAttempts = 0; // Hunting works again.
        }

        Issue(draft, HuntingCommandKind.Execute, action, action is DecisionAction.Attack or DecisionAction.Approach ? decision.Target : null, reason);
    }

    private void TryRecover(Draft draft)
    {
        if (!_settings.AutoRecover || draft.ErrorKind == HuntingErrorKind.PlayerDead
            || (draft.Now - _errorAt).TotalSeconds < _settings.ErrorRetryIntervalSeconds
            || (draft.ErrorKind == HuntingErrorKind.GameUnavailable && _gameState.Current.Status == GameStateStatus.Unavailable))
        {
            return;
        }

        _recoveryAttempts++;
        if (_recoveryAttempts > _settings.MaxRecoveryAttempts)
        {
            draft.Target = null;
            MoveTo(draft, HuntingState.Stopped, $"Stopped: {_settings.MaxRecoveryAttempts} automatic recovery attempt(s) did not help.");
            Issue(draft, HuntingCommandKind.Halt, DecisionAction.Wait, null, draft.Reason);
            return;
        }

        _memory = DecisionMemory.Empty;
        _unavailableSince = null;
        _postKillUntil = null;
        ResetEngagementEvidence();
        MoveTo(draft, HuntingState.Searching, $"Automatic recovery attempt {_recoveryAttempts} of {_settings.MaxRecoveryAttempts}.");
    }

    private void ResetEngagementEvidence()
    {
        _lastSeenTarget = null;
        _stateAvailableLastTick = false;
    }

    private static string OutcomeText(EngagementOutcome outcome) => outcome switch
    {
        EngagementOutcome.ConfirmedKill => "confirmed kill",
        EngagementOutcome.ProbableKill => "probable kill (vanished while being attacked)",
        _ => "lost (disappeared without sufficient evidence of death)",
    };

    private void EnterError(Draft draft, HuntingErrorKind kind, string reason)
    {
        draft.Target = null;
        MoveTo(draft, HuntingState.Error, reason);
        draft.ErrorKind = kind;
        _errorAt = draft.Now;
        _memory = _memory with { Target = null };
        Issue(draft, HuntingCommandKind.Halt, DecisionAction.Wait, null, reason);
    }

    /// <summary>Moves through the shortest permitted route of active states.</summary>
    private static void MoveVia(Draft draft, HuntingState to, string reason)
    {
        var route = HuntingTransitions.Route(draft.State, to)
            ?? throw new InvalidOperationException($"No permitted route from {draft.State} to {to}.");
        if (route.Count == 0)
        {
            draft.Reason = reason;
        }

        foreach (var step in route)
        {
            MoveTo(draft, step, reason);
        }
    }

    /// <summary>The single place where the state changes: validates the transition and keeps active-time accounting.</summary>
    private static void MoveTo(Draft draft, HuntingState to, string reason)
    {
        if (draft.State == to)
        {
            draft.Reason = reason;
            return;
        }

        if (!HuntingTransitions.IsAllowed(draft.State, to))
        {
            throw new InvalidOperationException($"Invalid hunting transition {draft.State} -> {to}.");
        }

        var wasActive = HuntingTransitions.IsActive(draft.State);
        var willBeActive = HuntingTransitions.IsActive(to);
        if (wasActive && !willBeActive && draft.Statistics.ActiveSince is { } since)
        {
            draft.Statistics = draft.Statistics with
            {
                AccumulatedActiveTime = draft.Statistics.AccumulatedActiveTime + (draft.Now - since),
                ActiveSince = null,
            };
        }
        else if (!wasActive && willBeActive)
        {
            draft.Statistics = draft.Statistics with { ActiveSince = draft.Now };
        }

        draft.Transitions.Add(new HuntingTransition(draft.State, to, reason, draft.Now));
        draft.State = to;
        draft.Reason = reason;
        if (to != HuntingState.Error)
        {
            draft.ErrorKind = HuntingErrorKind.None;
        }
    }

    /// <summary>Records a command unless it repeats the last one (same kind, action and target).</summary>
    private static void Issue(Draft draft, HuntingCommandKind kind, DecisionAction action, TrackedMonster? target, string reason)
    {
        var last = draft.Command ?? draft.From.LastCommand;
        if (last is not null && last.Kind == kind && last.Action == action && last.Target?.TrackId == target?.TrackId)
        {
            return;
        }

        draft.Command = new HuntingCommand(kind, action, target, reason, draft.Now);
    }

    private Published? Commit(Draft draft)
    {
        var from = draft.From;
        var lastCommand = draft.Command ?? from.LastCommand;
        var unchanged = draft.Transitions.Count == 0
            && draft.State == from.State
            && draft.ResumeState == from.ResumeState
            && draft.Target?.TrackId == from.Target?.TrackId
            && ReferenceEquals(lastCommand, from.LastCommand)
            && draft.Reason == from.Reason
            && draft.ErrorKind == from.ErrorKind
            && draft.Statistics == from.Statistics;
        if (unchanged)
        {
            return null;
        }

        // A new command carries the sequence of the snapshot that issues it, so consumers can discard late, older ones.
        var command = draft.Command is { } issued ? issued with { Sequence = from.Sequence + 1 } : null;
        var next = new HuntingSnapshot(from.Sequence + 1, draft.Now, draft.State, draft.ResumeState, draft.Target, command ?? from.LastCommand, draft.Reason, draft.ErrorKind, draft.Statistics);
        _current = next;
        return new Published(from, next, draft.Transitions, command);
    }

    private void Publish(Published? published)
    {
        if (published is null)
        {
            return;
        }

        foreach (var transition in published.Transitions)
        {
            if (transition.To == HuntingState.Error)
            {
                LogErrorEntered(transition.From.ToString(), transition.Reason);
            }
            else
            {
                LogTransition(transition.From.ToString(), transition.To.ToString(), transition.Reason);
            }
        }

        Raise(Changed, new HuntingChangedEventArgs(published.Previous, published.Current, published.Transitions));
        if (published.Command is { } command)
        {
            LogCommand(command.Kind.ToString(), command.Action.ToString(), command.Target?.Name ?? "-");
            Raise(CommandIssued, new HuntingCommandEventArgs(command));
        }
    }

    private void Raise<T>(EventHandler<T>? handlers, T args)
        where T : EventArgs
    {
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<T>>())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                LogSubscriberFailed(ex);
            }
        }
    }

    private HuntingCommandResult Reject(string message)
    {
        LogRejected(message);
        return HuntingCommandResult.Rejected(message);
    }

    // Debug: the user-facing lines for these are Module 10's activity records (decision N).
    [LoggerMessage(Level = LogLevel.Debug, Message = "Hunting {From} -> {To}: {Reason}")]
    private partial void LogTransition(string from, string to, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Hunting {From} -> Error: {Reason}")]
    private partial void LogErrorEntered(string from, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Target {Name} #{TrackId}: {Outcome}")]
    private partial void LogEngagementEnded(string name, long trackId, string outcome);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Hunting command {Kind} {Action} (target {Target})")]
    private partial void LogCommand(string kind, string action, string target);

    [LoggerMessage(Level = LogLevel.Information, Message = "Hunting command rejected: {Message}")]
    private partial void LogRejected(string message);

    [LoggerMessage(Level = LogLevel.Error, Message = "Hunting step failed")]
    private partial void LogFault(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A hunting subscriber threw an exception")]
    private partial void LogSubscriberFailed(Exception exception);

    /// <summary>Mutable working copy of the snapshot during one operation (under the lock).</summary>
    private sealed class Draft(HuntingSnapshot from, DateTimeOffset now)
    {
        public HuntingSnapshot From { get; } = from;

        public DateTimeOffset Now { get; } = now;

        public HuntingState State { get; set; } = from.State;

        public HuntingState? ResumeState { get; set; } = from.ResumeState;

        public TrackedMonster? Target { get; set; } = from.Target;

        public string Reason { get; set; } = from.Reason;

        public HuntingErrorKind ErrorKind { get; set; } = from.ErrorKind;

        public HuntingStatistics Statistics { get; set; } = from.Statistics;

        public HuntingCommand? Command { get; set; }

        public List<HuntingTransition> Transitions { get; } = [];
    }

    private sealed record Published(HuntingSnapshot Previous, HuntingSnapshot Current, IReadOnlyList<HuntingTransition> Transitions, HuntingCommand? Command);
}
