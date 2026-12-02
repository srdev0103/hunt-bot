using System.Globalization;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Automation.Configuration;
using LineageClassicHunter.Automation.Execution;
using LineageClassicHunter.Automation.Input;
using LineageClassicHunter.Infrastructure.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Automation;

/// <summary>
/// Default <see cref="IAutomationEngine"/>: executes the Hunting Engine's commands as input.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Attack</b>: left-click the monster's current position, repeated every <c>AttackRepeatMilliseconds</c>.</item>
/// <item><b>Approach</b>: left-click the ground just short of the monster, repeated every <c>MoveRepeatMilliseconds</c>.</item>
/// <item><b>Search</b>: left-click the corners of a patrol square around where searching began.</item>
/// <item><b>UseHealing / Rest</b>: press the configured key (skipped and reported if none is configured).</item>
/// <item><b>Halt</b>: cancel input in progress at once (held buttons/keys are released) and stop.</item>
/// </list>
/// Input is only sent while the game window is in the foreground and not minimized (checked live before every input),
/// clicks stay inside the client area, and inputs are at least <c>MinInputIntervalMilliseconds</c> apart.
/// </remarks>
internal sealed partial class AutomationEngine : IAutomationEngine, IDisposable
{
    private readonly IHuntingEngine _hunting;
    private readonly IInputController _input;
    private readonly IInputSender _sender;
    private readonly IWindowTracker _windowTracker;
    private readonly IGameStateProvider _gameState;
    private readonly IMonsterTracker _tracker;
    private readonly AutomationSettings _settings;
    private readonly ScreenProjection _projection;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AutomationEngine> _logger;
    private readonly PollingWorker? _worker;
    private readonly Lock _sync = new();

    private AutomationSnapshot _current = AutomationSnapshot.Initial;
    private HuntingCommand? _command;
    private CancellationTokenSource _commandCancellation = new();
    private DateTimeOffset _nextActionAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastInputAt = DateTimeOffset.MinValue;
    private WorldPosition? _searchHome;
    private int _waypointIndex;
    private DateTimeOffset _waypointSince;
    private bool _subscribed;
    private bool _disposed;

    // The newest hunting command sequence accepted (or halted at): older commands arriving late are ignored (D64).
    private long _commandSequence;

    public AutomationEngine(
        IHuntingEngine hunting,
        IInputController input,
        IInputSender sender,
        IWindowTracker windowTracker,
        IGameStateProvider gameState,
        IMonsterTracker tracker,
        IOptions<AutomationSettings> settings,
        IOptions<ScreenProjection> projection,
        TimeProvider timeProvider,
        ILogger<AutomationEngine> logger)
        : this(hunting, input, sender, windowTracker, gameState, tracker, settings, projection, timeProvider, logger, enableWorker: true)
    {
    }

    /// <summary>Test constructor: with <c>enableWorker: false</c>, tests drive <see cref="TickAsync"/> manually.</summary>
    internal AutomationEngine(
        IHuntingEngine hunting,
        IInputController input,
        IInputSender sender,
        IWindowTracker windowTracker,
        IGameStateProvider gameState,
        IMonsterTracker tracker,
        IOptions<AutomationSettings> settings,
        IOptions<ScreenProjection> projection,
        TimeProvider timeProvider,
        ILogger<AutomationEngine> logger,
        bool enableWorker)
    {
        ArgumentNullException.ThrowIfNull(hunting);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(windowTracker);
        ArgumentNullException.ThrowIfNull(gameState);
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(projection);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _hunting = hunting;
        _input = input;
        _sender = sender;
        _windowTracker = windowTracker;
        _gameState = gameState;
        _tracker = tracker;
        _settings = settings.Value;
        _projection = projection.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _worker = enableWorker ? new PollingWorker("Automation", _settings.TickInterval, TickAsync, timeProvider, logger) : null;
        if (!_settings.Enabled)
        {
            _current = _current with { Status = AutomationStatus.Disabled, Detail = "Automation is disabled in configuration: no input is sent." };
        }
    }

    public AutomationSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public bool IsEnabled => _settings.Enabled;

    public event EventHandler<AutomationChangedEventArgs>? Changed;

    /// <summary>Starts following hunting commands.</summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_subscribed)
            {
                return;
            }

            _hunting.CommandIssued += OnCommandIssued;
            _subscribed = true;
        }

        if (_settings.Enabled && _worker is { IsRunning: false })
        {
            _worker.Start();
        }
    }

    /// <summary>Stops following commands, halts input and releases the executor.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (_subscribed)
            {
                _hunting.CommandIssued -= OnCommandIssued;
                _subscribed = false;
            }
        }

        Halt("Automation stopped.");
        if (_worker is not null)
        {
            await _worker.StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Cancels any input in progress and drops the current command.</summary>
    public void Halt(string reason)
    {
        // Every command issued up to now is superseded: a late Execute from before the Pause/Stop must not revive input.
        var huntingSequence = _hunting.Current.Sequence;
        AutomationChangedEventArgs? change;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _commandSequence = Math.Max(_commandSequence, huntingSequence);
            _commandCancellation.Cancel();
            _commandCancellation.Dispose();
            _commandCancellation = new CancellationTokenSource();
            _command = null;
            change = Update(_settings.Enabled ? AutomationStatus.Halted : AutomationStatus.Disabled, null, _current.LastInput, _current.InputsSent, reason);
        }

        Raise(change);
    }

    /// <summary>The executor loop's timings (Module 10 performance monitoring).</summary>
    internal OperationMetrics WorkerMetrics => _worker?.Metrics ?? OperationMetrics.Empty;

    /// <summary>Idempotent: the container may dispose the same instance through several registrations.</summary>
    public void Dispose()
    {
        _worker?.Dispose();
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _commandCancellation.Cancel();
            _commandCancellation.Dispose();
        }
    }

    /// <summary>One executor step (called by the worker; tests call it directly).</summary>
    internal async Task TickAsync(CancellationToken stopToken)
    {
        HuntingCommand? command;
        CancellationToken commandToken;
        DateTimeOffset now;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            command = _command;
            commandToken = _commandCancellation.Token;
            now = _timeProvider.GetUtcNow();
            if (!_settings.Enabled || command is null || now < _nextActionAt
                || (now - _lastInputAt).TotalMilliseconds < _settings.MinInputIntervalMilliseconds)
            {
                return;
            }
        }

        var window = _windowTracker.Current.Window;
        if (_windowTracker.Current.Status != GameWindowStatus.Available || window is null
            || window.State == GameWindowState.Minimized || _sender.ForegroundWindow != window.Handle)
        {
            SetStatus(command, AutomationStatus.WaitingForWindow, "Waiting for the game window to be in the foreground; no input is sent meanwhile.");
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopToken, commandToken);
        try
        {
            await ExecuteAsync(command, window, now, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            // Halted or superseded mid-input; the controller already released buttons/keys.
        }
        catch (InputBlockedException ex)
        {
            LogInputBlocked(ex.Message);
            ScheduleNext(command, now.AddSeconds(_settings.FaultBackoffSeconds));
            SetStatus(command, AutomationStatus.Faulted, ex.Message);
        }
    }

    private async Task ExecuteAsync(HuntingCommand command, GameWindowInfo window, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var player = _gameState.Current.Player.Position;
        var client = window.ClientBounds;

        switch (command.Action)
        {
            case DecisionAction.Attack:
            case DecisionAction.Approach:
            {
                var target = command.Target is { } t ? _tracker.Current.Monsters.FirstOrDefault(m => m.TrackId == t.TrackId) ?? t : null;
                var attack = command.Action == DecisionAction.Attack;
                var repeat = TimeSpan.FromMilliseconds(attack ? _settings.AttackRepeatMilliseconds : _settings.MoveRepeatMilliseconds);
                ScreenPoint? point = target is null || player is not { } p ? null
                    : attack ? ClickPlanner.TargetPoint(target.Position, p, client, _projection, _settings.TargetClickOffsetY, _settings.ClientMarginPixels)
                    : ClickPlanner.ApproachPoint(target.Position, p, client, _projection, _settings.ApproachStopShortTiles, _settings.ClientMarginPixels);
                if (point is not { } click)
                {
                    ScheduleNext(command, now + repeat);
                    SetStatus(command, AutomationStatus.Executing, "Target or player position unknown (or on another map); nothing clicked.");
                    return;
                }

                await ClickAsync(command, click, now, repeat, $"{(attack ? "Attack" : "Move")} click {Describe(click)} on {target!.Name ?? "monster"} #{target.TrackId}", cancellationToken).ConfigureAwait(false);
                return;
            }

            case DecisionAction.Search:
            {
                var repeat = TimeSpan.FromMilliseconds(_settings.MoveRepeatMilliseconds);
                if (player is not { } position)
                {
                    ScheduleNext(command, now + repeat);
                    SetStatus(command, AutomationStatus.Executing, "Player position unknown; cannot search.");
                    return;
                }

                var waypoint = NextWaypoint(position, now);
                var click = ClickPlanner.GroundPoint(waypoint, position, client, _projection, _settings.ClientMarginPixels);
                if (click is { } point)
                {
                    await ClickAsync(command, point, now, repeat, $"Search move click {Describe(point)} (waypoint {_waypointIndex + 1}/4)", cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            case DecisionAction.UseHealing:
                await PressAsync(command, _settings.Keys.Heal, "Heal", "Automation:Keys:Heal", now, TimeSpan.FromMilliseconds(_settings.HealRepeatMilliseconds), cancellationToken).ConfigureAwait(false);
                return;

            case DecisionAction.Rest:
                await PressAsync(command, _settings.Keys.Rest, "Rest", "Automation:Keys:Rest", now, null, cancellationToken).ConfigureAwait(false);
                return;

            default:
                ScheduleNext(command, now.AddMilliseconds(250));
                SetStatus(command, AutomationStatus.Executing, "Waiting (no input for this action).");
                return;
        }
    }

    private async Task ClickAsync(HuntingCommand command, ScreenPoint point, DateTimeOffset now, TimeSpan repeat, string description, CancellationToken cancellationToken)
    {
        await _input.ClickAsync(point, MouseButton.Left, TimeSpan.FromMilliseconds(_settings.ClickHoldMilliseconds), cancellationToken).ConfigureAwait(false);
        Sent(command, now, now + repeat, description);
    }

    private async Task PressAsync(HuntingCommand command, string keyName, string label, string settingName, DateTimeOffset now, TimeSpan? repeat, CancellationToken cancellationToken)
    {
        var next = repeat is { } r ? now + r : DateTimeOffset.MaxValue;
        if (!VirtualKeys.TryParse(keyName, out var virtualKey))
        {
            ScheduleNext(command, next);
            SetStatus(command, AutomationStatus.Executing, $"{label} requested but no key is configured ({settingName}); skipped.");
            return;
        }

        await _input.PressKeyAsync(virtualKey, TimeSpan.FromMilliseconds(_settings.KeyHoldMilliseconds), cancellationToken).ConfigureAwait(false);
        Sent(command, now, next, $"{label} key {keyName.Trim()}");
    }

    private WorldPosition NextWaypoint(WorldPosition player, DateTimeOffset now)
    {
        lock (_sync)
        {
            if (_searchHome is null)
            {
                _searchHome = player;
                _waypointIndex = 0;
                _waypointSince = now;
            }

            var waypoints = ClickPlanner.SearchWaypoints(_searchHome.Value, _settings.SearchRadiusTiles);
            var reached = player.DistanceTo(waypoints[_waypointIndex]) is { } distance && distance <= _settings.SearchWaypointToleranceTiles;
            if (reached || (now - _waypointSince).TotalSeconds > _settings.SearchWaypointTimeoutSeconds)
            {
                _waypointIndex = (_waypointIndex + 1) % waypoints.Count;
                _waypointSince = now;
            }

            return waypoints[_waypointIndex];
        }
    }

    private void OnCommandIssued(object? sender, HuntingCommandEventArgs e)
    {
        AutomationChangedEventArgs? change;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            // Events are raised after the Hunting Engine's lock is released, so they can arrive out of order.
            if (e.Command.Sequence > 0)
            {
                if (e.Command.Sequence <= _commandSequence)
                {
                    return; // Older than a command (or a halt) already applied.
                }

                _commandSequence = e.Command.Sequence;
            }

            // A new command supersedes the old one immediately, cancelling any input in progress.
            _commandCancellation.Cancel();
            _commandCancellation.Dispose();
            _commandCancellation = new CancellationTokenSource();
            _nextActionAt = DateTimeOffset.MinValue;

            var command = e.Command;
            if (command.Kind == HuntingCommandKind.Halt)
            {
                _command = null;
                _searchHome = null;
                change = Update(_settings.Enabled ? AutomationStatus.Halted : AutomationStatus.Disabled, null, _current.LastInput, _current.InputsSent, command.Reason);
            }
            else
            {
                if (command.Action != DecisionAction.Search)
                {
                    _searchHome = null; // A new search starts a new patrol around wherever the player is then.
                }

                _command = command;
                change = Update(_settings.Enabled ? AutomationStatus.Executing : AutomationStatus.Disabled, command, _current.LastInput, _current.InputsSent, command.Reason);
            }
        }

        Raise(change);
    }

    private void ScheduleNext(HuntingCommand command, DateTimeOffset at)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_command, command))
            {
                _nextActionAt = at;
            }
        }
    }

    private void Sent(HuntingCommand command, DateTimeOffset now, DateTimeOffset next, string description)
    {
        AutomationChangedEventArgs? change;
        lock (_sync)
        {
            _lastInputAt = now;
            var current = ReferenceEquals(_command, command);
            if (current)
            {
                _nextActionAt = next;
            }

            // The input went out, so it is counted either way. If a Halt (or a newer command) arrived while it was being
            // sent, that status stands: re-marking "Executing" here would report activity after Stop.
            change = current
                ? Update(AutomationStatus.Executing, _command, description, _current.InputsSent + 1, null)
                : Update(_current.Status, _command, description, _current.InputsSent + 1, _current.Detail);
        }

        LogInput(description);
        Raise(change);
    }

    private void SetStatus(HuntingCommand command, AutomationStatus status, string detail)
    {
        AutomationChangedEventArgs? change;
        lock (_sync)
        {
            if (!ReferenceEquals(_command, command))
            {
                return; // Superseded meanwhile.
            }

            change = Update(status, command, _current.LastInput, _current.InputsSent, detail);
        }

        Raise(change);
    }

    /// <summary>Builds the next snapshot under the lock; returns the event to raise, or null if nothing changed.</summary>
    private AutomationChangedEventArgs? Update(AutomationStatus status, HuntingCommand? command, string? lastInput, long inputsSent, string? detail)
    {
        var previous = _current;
        if (previous.Status == status && ReferenceEquals(previous.Command, command) && previous.LastInput == lastInput
            && previous.InputsSent == inputsSent && previous.Detail == detail)
        {
            return null;
        }

        _current = new AutomationSnapshot(previous.Sequence + 1, _timeProvider.GetUtcNow(), status, command, lastInput, inputsSent, detail);
        return new AutomationChangedEventArgs(previous, _current);
    }

    private void Raise(AutomationChangedEventArgs? change)
    {
        if (change is null || Changed is not { } handlers)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<AutomationChangedEventArgs>>())
        {
            try
            {
                handler(this, change);
            }
            catch (Exception ex)
            {
                LogSubscriberFailed(ex);
            }
        }
    }

    private static string Describe(ScreenPoint point) => string.Create(CultureInfo.InvariantCulture, $"({point.X}, {point.Y})");

    [LoggerMessage(Level = LogLevel.Debug, Message = "Input: {Description}")]
    private partial void LogInput(string description);

    // Debug: the user-facing warning is Module 10's InputBlocked activity record (decision N).
    [LoggerMessage(Level = LogLevel.Debug, Message = "Input blocked: {Message}")]
    private partial void LogInputBlocked(string message);

    [LoggerMessage(Level = LogLevel.Error, Message = "An automation subscriber threw an exception")]
    private partial void LogSubscriberFailed(Exception exception);
}
