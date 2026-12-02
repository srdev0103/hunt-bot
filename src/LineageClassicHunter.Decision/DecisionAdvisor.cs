using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Infrastructure.Hosting;
using Microsoft.Extensions.Logging;

namespace LineageClassicHunter.Decision;

/// <summary>
/// Default <see cref="IDecisionAdvisor"/>: re-runs the decision engine whenever the game state or tracking changes,
/// keeping the decision memory between evaluations. Advisory only: nothing is executed.
/// </summary>
internal sealed partial class DecisionAdvisor : IDecisionAdvisor, IDisposable
{
    private readonly IGameStateProvider _gameState;
    private readonly IMonsterTracker _tracker;
    private readonly IDecisionEngine _engine;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DecisionAdvisor> _logger;
    private readonly Lock _sync = new();
    private readonly OperationRecorder _evaluations;
    private DecisionSnapshot _current = DecisionSnapshot.Initial;
    private DecisionMemory _memory = DecisionMemory.Empty;
    private bool _subscribed;

    public DecisionAdvisor(IGameStateProvider gameState, IMonsterTracker tracker, IDecisionEngine engine, TimeProvider timeProvider, ILogger<DecisionAdvisor> logger)
    {
        ArgumentNullException.ThrowIfNull(gameState);
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _gameState = gameState;
        _tracker = tracker;
        _engine = engine;
        _timeProvider = timeProvider;
        _logger = logger;
        _evaluations = new OperationRecorder(timeProvider);
    }

    /// <summary>Evaluation timings (Module 10 performance monitoring).</summary>
    internal OperationMetrics EvaluationMetrics => _evaluations.Snapshot();

    public DecisionSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event EventHandler<DecisionChangedEventArgs>? Changed;

    public void Start()
    {
        lock (_sync)
        {
            if (_subscribed)
            {
                return;
            }

            _gameState.Changed += OnInputChanged;
            _tracker.Changed += OnInputChanged;
            _subscribed = true;
        }

        Evaluate();
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (!_subscribed)
            {
                return;
            }

            _gameState.Changed -= OnInputChanged;
            _tracker.Changed -= OnInputChanged;
            _subscribed = false;
        }
    }

    public void Dispose() => Stop();

    public DecisionSnapshot Evaluate()
    {
        var started = _evaluations.Start();
        try
        {
            return EvaluateCore();
        }
        finally
        {
            _evaluations.Record(started);
        }
    }

    private DecisionSnapshot EvaluateCore()
    {
        DecisionSnapshot previous;
        DecisionSnapshot next;
        lock (_sync)
        {
            previous = _current;
            var now = _timeProvider.GetUtcNow();
            var result = _engine.Decide(new DecisionContext(_gameState.Current, _tracker.Current, _memory, now));
            _memory = result.NextMemory;

            if (previous.Result is { } last && IsSameRecommendation(last, result))
            {
                return previous;
            }

            next = new DecisionSnapshot(previous.Sequence + 1, now, result);
            _current = next;
        }

        Publish(previous, next);
        return next;
    }

    /// <summary>Same action, target, reason and (rounded) distance: not worth an event.</summary>
    private static bool IsSameRecommendation(DecisionResult a, DecisionResult b) =>
        a.Action == b.Action
        && a.Target?.TrackId == b.Target?.TrackId
        && a.Reason == b.Reason
        && Math.Round(a.TargetDistance ?? -1, 1) == Math.Round(b.TargetDistance ?? -1, 1);

    private void OnInputChanged(object? sender, EventArgs e)
    {
        try
        {
            Evaluate();
        }
        catch (Exception ex)
        {
            LogEvaluationFailed(ex);
        }
    }

    private void Publish(DecisionSnapshot previous, DecisionSnapshot next)
    {
        var result = next.Result!;
        if (result.TargetChange is TargetChange.Acquired or TargetChange.Switched or TargetChange.Lost)
        {
            LogTargetChange(result.TargetChange.ToString(), result.Target?.Name ?? "-", result.Target?.TrackId ?? 0, result.Reason);
        }
        else if (previous.Result?.Action != result.Action)
        {
            LogActionChange(result.Action.ToString(), result.Reason);
        }

        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        var args = new DecisionChangedEventArgs(previous, next);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<DecisionChangedEventArgs>>())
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Decision (advisory): target {Change} {Name} #{TrackId}: {Reason}")]
    private partial void LogTargetChange(string change, string name, long trackId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Decision (advisory): {Action}: {Reason}")]
    private partial void LogActionChange(string action, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Decision evaluation failed")]
    private partial void LogEvaluationFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A decision subscriber threw an exception")]
    private partial void LogSubscriberFailed(Exception exception);
}
