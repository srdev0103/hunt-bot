using System.Globalization;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using Microsoft.Extensions.Logging;

namespace LineageClassicHunter.Monitoring;

/// <summary>
/// Default <see cref="IRuntimeStatusMonitor"/>: re-evaluates every module's health with <see cref="HealthRules"/>
/// whenever one of them reports a change, and publishes a new <see cref="RuntimeStatus"/> when a health level or summary changed.
/// </summary>
/// <remarks>
/// The application manager is taken lazily: it depends on every module, including Module 10, so a direct constructor
/// dependency would be a cycle (which the container cannot detect through factory registrations: it would deadlock).
/// It is first used when monitoring starts, by which time the manager exists.
/// </remarks>
internal sealed partial class RuntimeStatusMonitor : IRuntimeStatusMonitor, IDisposable
{
    private readonly Lazy<IApplicationManager> _application;
    private readonly IProcessMonitor _process;
    private readonly IWindowTracker _window;
    private readonly IMemoryInspector _memory;
    private readonly IGameStateProvider _gameState;
    private readonly IMonsterDetector _detector;
    private readonly IMonsterTracker _tracker;
    private readonly IHuntingEngine _hunting;
    private readonly IAutomationEngine _automation;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RuntimeStatusMonitor> _logger;
    private readonly Lock _sync = new();
    private RuntimeStatus _current = RuntimeStatus.Initial;
    private bool _started;

    public RuntimeStatusMonitor(
        Lazy<IApplicationManager> application,
        IProcessMonitor process,
        IWindowTracker window,
        IMemoryInspector memory,
        IGameStateProvider gameState,
        IMonsterDetector detector,
        IMonsterTracker tracker,
        IHuntingEngine hunting,
        IAutomationEngine automation,
        TimeProvider timeProvider,
        ILogger<RuntimeStatusMonitor> logger)
    {
        _application = application ?? throw new ArgumentNullException(nameof(application));
        _process = process ?? throw new ArgumentNullException(nameof(process));
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _gameState = gameState ?? throw new ArgumentNullException(nameof(gameState));
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _hunting = hunting ?? throw new ArgumentNullException(nameof(hunting));
        _automation = automation ?? throw new ArgumentNullException(nameof(automation));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public RuntimeStatus Current
    {
        get
        {
            lock (_sync)
            {
                return _current.Modules.Count == 0 ? Build(_current) : _current;
            }
        }
    }

    public event EventHandler? Changed;

    public void Start()
    {
        lock (_sync)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            _application.Value.StateChanged += OnChanged;
            _process.Changed += OnChanged;
            _window.Changed += OnChanged;
            _memory.Changed += OnChanged;
            _gameState.Changed += OnChanged;
            _detector.Changed += OnChanged;
            _tracker.Changed += OnChanged;
            _hunting.Changed += OnChanged;
            _automation.Changed += OnChanged;
        }

        Refresh();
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
            _application.Value.StateChanged -= OnChanged;
            _process.Changed -= OnChanged;
            _window.Changed -= OnChanged;
            _memory.Changed -= OnChanged;
            _gameState.Changed -= OnChanged;
            _detector.Changed -= OnChanged;
            _tracker.Changed -= OnChanged;
            _hunting.Changed -= OnChanged;
            _automation.Changed -= OnChanged;
        }
    }

    public void Dispose() => Stop();

    /// <summary>Re-evaluates now; returns true when the status changed.</summary>
    public bool Refresh()
    {
        bool changed;
        lock (_sync)
        {
            var next = Build(_current);
            changed = next.Application != _current.Application || !next.Modules.SequenceEqual(_current.Modules);
            if (changed)
            {
                _current = next;
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return changed;
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        try
        {
            Refresh();
        }
        catch (Exception ex)
        {
            LogRefreshFailed(ex);
        }
    }

    /// <summary>Builds the status; a module keeps its <see cref="ModuleHealth.Since"/> while its health level is unchanged.</summary>
    private RuntimeStatus Build(RuntimeStatus previous)
    {
        var now = _timeProvider.GetUtcNow();
        var process = _process.Current;
        var window = _window.Current;
        var memory = _memory.Current;
        var state = _gameState.Current;
        var detection = _detector.Current;
        var tracking = _tracker.Current;
        var hunting = _hunting.Current;
        var automation = _automation.Current;

        var rows = new (string Module, HealthLevel Health, string Summary)[]
        {
            ("Game process", HealthRules.Of(process), Describe(process)),
            ("Game window", HealthRules.Of(window), Describe(window)),
            ("Memory Inspection", HealthRules.Of(memory), Describe(memory)),
            ("Game State", HealthRules.Of(state), Describe(state)),
            ("Detection", HealthRules.Of(detection), Describe(detection)),
            ("Monster Tracking", tracking.Sequence == 0 ? HealthLevel.Inactive : HealthLevel.Good, Count(tracking.Monsters.Count, "monster")),
            ("Hunting Engine", HealthRules.Of(hunting), Describe(hunting)),
            ("Automation", HealthRules.Of(automation), Describe(automation)),
        };

        var modules = rows.Select(r =>
        {
            var before = previous.Modules.FirstOrDefault(m => m.Module == r.Module);
            var since = before is not null && before.Health == r.Health ? before.Since : now;
            return new ModuleHealth(r.Module, r.Health, r.Summary, since);
        }).ToList();
        return new RuntimeStatus(now, _application.Value.State, modules);
    }

    private static string Describe(GameProcessSnapshot s) => s.Process is { } p
        ? string.Create(CultureInfo.InvariantCulture, $"{s.Status}: {p.ProcessName} (PID {p.ProcessId}){(p.IsInformationRestricted ? ", restricted" : string.Empty)}")
        : s.Status == GameProcessStatus.SelectionRequired ? $"{s.Candidates.Count} instances: selection required" : s.Status.ToString();

    private static string Describe(GameWindowSnapshot s) => s.Window is { } w
        ? string.Create(CultureInfo.InvariantCulture, $"{w.ClientBounds.Width}x{w.ClientBounds.Height}, {w.State}{(w.IsForeground ? ", foreground" : string.Empty)}{(w.IsResponding ? string.Empty : ", not responding")}")
        : s.Status.ToString();

    private static string Describe(MemoryInspectionSnapshot s) => s.Status == MemoryInspectionStatus.Attached
        ? string.Create(CultureInfo.InvariantCulture, $"Attached, {s.ValidFieldCount}/{s.Fields.Count} fields valid")
        : s.Status.ToString();

    private static string Describe(GameState s) => s.Issues.Count == 0
        ? s.Status.ToString()
        : string.Create(CultureInfo.InvariantCulture, $"{s.Status}, {Count(s.Issues.Count, "issue")}");

    private static string Describe(DetectionSnapshot s) => s.Status == DetectionStatus.Ok
        ? Count(s.Detections.Count, "detection")
        : s.Status.ToString();

    private static string Describe(HuntingSnapshot s) => s.State == HuntingState.Error ? $"Error ({s.ErrorKind})" : s.State.ToString();

    private static string Describe(AutomationSnapshot s) => s.Status.ToString();

    private static string Count(int count, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Updating the runtime status failed")]
    private partial void LogRefreshFailed(Exception exception);
}
