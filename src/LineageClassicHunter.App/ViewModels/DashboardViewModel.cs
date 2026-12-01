using System.Collections.ObjectModel;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Threading;
using LineageClassicHunter.Core.Configuration;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.App.ViewModels;

/// <summary>
/// Main dashboard view model. Observes application services only (never internal engine implementations).
/// </summary>
/// <remarks>
/// Application status, game process/window status (Phase 2) and recent activity are live. Hunting status, current target,
/// kill count and runtime are displayed as "not available" because the services that produce them
/// (Hunting Engine, Phase 7; Monitoring, later phases) do not exist yet. Start / Pause / Resume / Stop
/// are shown disabled until the Hunting and Automation engines are implemented (Phases 7–8).
/// </remarks>
public sealed class DashboardViewModel : ObservableObject, IDisposable
{
    public const string NotAvailableText = "—";
    public const string HuntingNotAvailableText = "Not available";
    public const string HuntingControlsUnavailableReason = "Hunting controls become available when the Hunting and Automation engines are implemented (Phases 7–8).";

    private readonly IApplicationManager _applicationManager;
    private readonly IActivityFeed _activityFeed;
    private readonly IProcessMonitor _processMonitor;
    private readonly IWindowTracker _windowTracker;
    private readonly IMemoryInspector _memoryInspector;
    private readonly IGameStateProvider _gameStateProvider;
    private readonly IMonsterDetector _detector;
    private readonly IMonsterTracker _tracker;
    private readonly IDecisionAdvisor _decisionAdvisor;
    private readonly IUiDispatcher _dispatcher;
    private readonly HashSet<ActivityEntry> _snapshotEntries = new(ReferenceEqualityComparer.Instance);
    private ApplicationState _applicationState;
    private GameProcessSnapshot _gameProcess;
    private GameWindowSnapshot _gameWindow;
    private MemoryInspectionSnapshot _memory;
    private GameState _gameState;
    private DetectionSnapshot _detection;
    private TrackingSnapshot _tracking;
    private DecisionSnapshot _decision;
    private bool _disposed;

    public DashboardViewModel(
        IApplicationManager applicationManager,
        IActivityFeed activityFeed,
        IProcessMonitor processMonitor,
        IWindowTracker windowTracker,
        IMemoryInspector memoryInspector,
        IGameStateProvider gameStateProvider,
        IMonsterDetector detector,
        IMonsterTracker tracker,
        IDecisionAdvisor decisionAdvisor,
        IUiDispatcher dispatcher,
        IOptions<ApplicationSettings> settings)
    {
        ArgumentNullException.ThrowIfNull(decisionAdvisor);
        _decisionAdvisor = decisionAdvisor;
        ArgumentNullException.ThrowIfNull(applicationManager);
        ArgumentNullException.ThrowIfNull(activityFeed);
        ArgumentNullException.ThrowIfNull(processMonitor);
        ArgumentNullException.ThrowIfNull(windowTracker);
        ArgumentNullException.ThrowIfNull(memoryInspector);
        ArgumentNullException.ThrowIfNull(gameStateProvider);
        ArgumentNullException.ThrowIfNull(detector);
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(settings);

        _detector = detector;
        _tracker = tracker;

        _applicationManager = applicationManager;
        _activityFeed = activityFeed;
        _processMonitor = processMonitor;
        _windowTracker = windowTracker;
        _memoryInspector = memoryInspector;
        _gameStateProvider = gameStateProvider;
        _dispatcher = dispatcher;
        Title = settings.Value.Title;
        MaxActivityEntries = activityFeed.Capacity;

        // Subscribe before taking the snapshot so no entry is lost; entries that arrive in
        // between are recognised (by reference) and not added twice.
        _applicationManager.StateChanged += OnApplicationStateChanged;
        _activityFeed.EntryAdded += OnActivityEntryAdded;
        _processMonitor.Changed += OnGameProcessChanged;
        _windowTracker.Changed += OnGameWindowChanged;
        _memoryInspector.Changed += OnMemoryChanged;
        _gameStateProvider.Changed += OnGameStateChanged;
        _detector.Changed += OnDetectionChanged;
        _tracker.Changed += OnTrackingChanged;
        _decisionAdvisor.Changed += OnDecisionChanged;
        _decision = decisionAdvisor.Current;
        _detection = detector.Current;
        _tracking = tracker.Current;

        _applicationState = applicationManager.State;
        _gameProcess = processMonitor.Current;
        _gameWindow = windowTracker.Current;
        _memory = memoryInspector.Current;
        _gameState = gameStateProvider.Current;
        foreach (var entry in activityFeed.GetRecent())
        {
            _snapshotEntries.Add(entry);
            RecentActivity.Insert(0, entry);
        }
    }

    public string Title { get; }

    public int MaxActivityEntries { get; }

    /// <summary>Recent activity, newest first.</summary>
    public ObservableCollection<ActivityEntry> RecentActivity { get; } = [];

    public ApplicationState ApplicationState
    {
        get => _applicationState;
        private set
        {
            if (SetProperty(ref _applicationState, value))
            {
                OnPropertyChanged(nameof(ApplicationStatusText));
            }
        }
    }

    public string ApplicationStatusText => ApplicationState.ToString();

    // ---- Phase 2: Windows Integration status ----
    public GameProcessSnapshot GameProcess
    {
        get => _gameProcess;
        private set
        {
            if (SetProperty(ref _gameProcess, value))
            {
                OnPropertyChanged(nameof(GameProcessText));
            }
        }
    }

    public string GameProcessText => GameStatusFormatter.FormatProcess(GameProcess);

    public GameWindowSnapshot GameWindow
    {
        get => _gameWindow;
        private set
        {
            if (SetProperty(ref _gameWindow, value))
            {
                OnPropertyChanged(nameof(GameWindowText));
            }
        }
    }

    public string GameWindowText => GameStatusFormatter.FormatWindow(GameWindow);

    // ---- Phase 3: Memory Inspection status ----
    public MemoryInspectionSnapshot Memory
    {
        get => _memory;
        private set
        {
            if (SetProperty(ref _memory, value))
            {
                OnPropertyChanged(nameof(MemoryText));
            }
        }
    }

    public string MemoryText => GameStatusFormatter.FormatMemory(Memory);

    // ---- Phase 4: centralized game state ----
    public GameState GameState
    {
        get => _gameState;
        private set
        {
            if (SetProperty(ref _gameState, value))
            {
                OnPropertyChanged(nameof(GameStateText));
                OnPropertyChanged(nameof(GameStateIssuesText));
            }
        }
    }

    public string GameStateText => GameStatusFormatter.FormatGameState(GameState);

    // ---- Phase 5: detection and tracking ----
    public string MonstersText => GameStatusFormatter.FormatTracking(_tracking);

    public string DetectionText => GameStatusFormatter.FormatDetection(_detection);

    /// <summary>Validation issues, one per line (shown as a tooltip).</summary>
    public string? GameStateIssuesText => GameState.Issues.Count == 0
        ? null
        : string.Join(Environment.NewLine, GameState.Issues.Select(i => $"{i.Severity}: {i.Subject}: {i.Message}"));

    // ---- Phase 1: not yet backed by a service (see class remarks). ----
    public string HuntingStatusText => HuntingNotAvailableText;

    /// <summary>Phase 6: the decision engine's recommended target and action (advisory until Phase 7).</summary>
    public string CurrentTargetText => GameStatusFormatter.FormatDecision(_decision);

    public string? DecisionDetailText => GameStatusFormatter.FormatDecisionDetail(_decision);

    public string KillCountText => NotAvailableText;

    public string RuntimeDurationText => NotAvailableText;

    public bool AreHuntingControlsEnabled => false;

    public string HuntingControlsToolTip => HuntingControlsUnavailableReason;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _applicationManager.StateChanged -= OnApplicationStateChanged;
        _activityFeed.EntryAdded -= OnActivityEntryAdded;
        _processMonitor.Changed -= OnGameProcessChanged;
        _windowTracker.Changed -= OnGameWindowChanged;
        _memoryInspector.Changed -= OnMemoryChanged;
        _gameStateProvider.Changed -= OnGameStateChanged;
        _detector.Changed -= OnDetectionChanged;
        _tracker.Changed -= OnTrackingChanged;
        _decisionAdvisor.Changed -= OnDecisionChanged;
    }

    private void OnDecisionChanged(object? sender, DecisionChangedEventArgs e) =>
        _dispatcher.Post(() =>
        {
            _decision = e.Current;
            OnPropertyChanged(nameof(CurrentTargetText));
            OnPropertyChanged(nameof(DecisionDetailText));
        });

    private void OnDetectionChanged(object? sender, DetectionChangedEventArgs e) =>
        _dispatcher.Post(() =>
        {
            _detection = e.Current;
            OnPropertyChanged(nameof(DetectionText));
        });

    private void OnTrackingChanged(object? sender, TrackingChangedEventArgs e) =>
        _dispatcher.Post(() =>
        {
            _tracking = e.Current;
            OnPropertyChanged(nameof(MonstersText));
        });

    private void OnGameStateChanged(object? sender, GameStateChangedEventArgs e) =>
        _dispatcher.Post(() => GameState = e.Current);

    private void OnMemoryChanged(object? sender, MemoryInspectionChangedEventArgs e) =>
        _dispatcher.Post(() => Memory = e.Current);

    private void OnApplicationStateChanged(object? sender, ApplicationStateChangedEventArgs e) =>
        _dispatcher.Post(() => ApplicationState = e.Current);

    private void OnGameProcessChanged(object? sender, GameProcessChangedEventArgs e) =>
        _dispatcher.Post(() => GameProcess = e.Current);

    private void OnGameWindowChanged(object? sender, GameWindowChangedEventArgs e) =>
        _dispatcher.Post(() => GameWindow = e.Current);

    private void OnActivityEntryAdded(object? sender, ActivityEntry entry) =>
        _dispatcher.Post(() => AddActivityEntry(entry));

    private void AddActivityEntry(ActivityEntry entry)
    {
        if (_snapshotEntries.Count > 0 && _snapshotEntries.Remove(entry))
        {
            return;
        }

        RecentActivity.Insert(0, entry);
        while (RecentActivity.Count > MaxActivityEntries)
        {
            RecentActivity.RemoveAt(RecentActivity.Count - 1);
        }
    }
}
