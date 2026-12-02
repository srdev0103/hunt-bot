using System.Collections.ObjectModel;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Diagnostics;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Theming;
using LineageClassicHunter.App.Threading;
using LineageClassicHunter.Core.Configuration;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.App.ViewModels;

/// <summary>
/// Main dashboard view model. Observes application services only (never internal engine implementations).
/// </summary>
/// <remarks>
/// Every row is live and has a <see cref="StatusTone"/> for its indicator. Start / Pause / Resume / Stop go through
/// <see cref="IHuntingSessionController"/>; each command is enabled only in the hunting states where it is valid.
/// Settings and the theme go through <see cref="ISettingsDialog"/> and <see cref="IThemeService"/>.
/// </remarks>
public sealed class DashboardViewModel : ObservableObject, IDisposable
{
    public const string NotAvailableText = "—";
    public const string HuntingControlsHint = "After Start, click into the game window: input is only sent while the game window is in the foreground. Clicking any other window pauses input.";

    private static readonly TimeSpan RuntimeRefreshInterval = TimeSpan.FromSeconds(1);

    private readonly IApplicationManager _applicationManager;
    private readonly IActivityFeed _activityFeed;
    private readonly IProcessMonitor _processMonitor;
    private readonly IWindowTracker _windowTracker;
    private readonly IMemoryInspector _memoryInspector;
    private readonly IGameStateProvider _gameStateProvider;
    private readonly IMonsterDetector _detector;
    private readonly IMonsterTracker _tracker;
    private readonly IDecisionAdvisor _decisionAdvisor;
    private readonly IHuntingEngine _hunting;
    private readonly IHuntingSessionController _session;
    private readonly IAutomationEngine _automation;
    private readonly IThemeService _theme;
    private readonly ISettingsDialog _settingsDialog;
    private readonly IUiDispatcher _dispatcher;
    private readonly TimeProvider _timeProvider;
    private readonly ITimer _runtimeTimer;
    private readonly HashSet<ActivityEntry> _snapshotEntries = new(ReferenceEqualityComparer.Instance);
    private ApplicationState _applicationState;
    private GameProcessSnapshot _gameProcess;
    private GameWindowSnapshot _gameWindow;
    private MemoryInspectionSnapshot _memory;
    private GameState _gameState;
    private DetectionSnapshot _detection;
    private TrackingSnapshot _tracking;
    private DecisionSnapshot _decision;
    private HuntingSnapshot _huntingSnapshot;
    private AutomationSnapshot _automationSnapshot;
    private string? _controlMessage;
    private string? _pendingRestartText;
    private readonly IHuntingStatisticsMonitor _statistics;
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
        IHuntingEngine hunting,
        IHuntingSessionController session,
        IAutomationEngine automation,
        IThemeService theme,
        ISettingsDialog settingsDialog,
        IUiDispatcher dispatcher,
        TimeProvider timeProvider,
        IOptions<ApplicationSettings> settings,
        ProcessSelectionViewModel processSelection,
        IDiagnosticsDialog diagnosticsDialog,
        IHuntingStatisticsMonitor statistics,
        ICalibrationDialog calibrationDialog)
    {
        ArgumentNullException.ThrowIfNull(processSelection);
        ArgumentNullException.ThrowIfNull(diagnosticsDialog);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(calibrationDialog);
        ProcessSelection = processSelection;
        _statistics = statistics;
        OpenDiagnosticsCommand = new RelayCommand(diagnosticsDialog.Show);
        OpenCalibrationCommand = new RelayCommand(() => calibrationDialog.Show(() => PendingRestartText = PendingRestartNotice));
        _statistics.Changed += OnStatisticsChanged;
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(automation);
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(settingsDialog);
        _session = session;
        _automation = automation;
        _theme = theme;
        _settingsDialog = settingsDialog;
        ArgumentNullException.ThrowIfNull(applicationManager);
        ArgumentNullException.ThrowIfNull(activityFeed);
        ArgumentNullException.ThrowIfNull(processMonitor);
        ArgumentNullException.ThrowIfNull(windowTracker);
        ArgumentNullException.ThrowIfNull(memoryInspector);
        ArgumentNullException.ThrowIfNull(gameStateProvider);
        ArgumentNullException.ThrowIfNull(detector);
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(decisionAdvisor);
        ArgumentNullException.ThrowIfNull(hunting);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(settings);

        _applicationManager = applicationManager;
        _activityFeed = activityFeed;
        _processMonitor = processMonitor;
        _windowTracker = windowTracker;
        _memoryInspector = memoryInspector;
        _gameStateProvider = gameStateProvider;
        _detector = detector;
        _tracker = tracker;
        _decisionAdvisor = decisionAdvisor;
        _hunting = hunting;
        _dispatcher = dispatcher;
        _timeProvider = timeProvider;
        Title = settings.Value.Title;
        MaxActivityEntries = activityFeed.Capacity;

        // Commands first: event handlers below refresh their CanExecute.
        _huntingSnapshot = hunting.Current;
        _automationSnapshot = automation.Current;
        StartCommand = new RelayCommand(() => Report(_session.Start()), () => _huntingSnapshot.State is HuntingState.Idle or HuntingState.Stopped);
        PauseCommand = new RelayCommand(() => Report(_session.Pause()), () => _huntingSnapshot.IsActive);
        ResumeCommand = new RelayCommand(() => Report(_session.Resume()), () => _huntingSnapshot.State == HuntingState.Paused);
        StopCommand = new AsyncRelayCommand(
            async () => Report(await _session.StopAsync().ConfigureAwait(true)),
            () => _huntingSnapshot.State is not (HuntingState.Idle or HuntingState.Stopped),
            ex => ControlMessage = $"Stop failed: {ex.Message}");
        OpenSettingsCommand = new RelayCommand(OpenSettings);
        ToggleThemeCommand = new RelayCommand(() => _theme.SetTheme(_theme.IsDark ? AppTheme.Light : AppTheme.Dark));
        ClearActivityCommand = new RelayCommand(RecentActivity.Clear);
        _theme.Changed += OnThemeChanged;

        // Subscribe before taking the snapshots so no change is lost; activity entries that arrive in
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
        _hunting.Changed += OnHuntingChanged;
        _automation.Changed += OnAutomationChanged;

        _applicationState = applicationManager.State;
        _gameProcess = processMonitor.Current;
        _gameWindow = windowTracker.Current;
        _memory = memoryInspector.Current;
        _gameState = gameStateProvider.Current;
        _detection = detector.Current;
        _tracking = tracker.Current;
        _decision = decisionAdvisor.Current;
        _huntingSnapshot = hunting.Current;
        foreach (var entry in activityFeed.GetRecent())
        {
            _snapshotEntries.Add(entry);
            RecentActivity.Insert(0, entry);
        }

        // The runtime clock advances without hunting events, so refresh it once per second while hunting.
        _runtimeTimer = timeProvider.CreateTimer(_ => OnRuntimeTick(), null, RuntimeRefreshInterval, RuntimeRefreshInterval);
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
                OnPropertyChanged(nameof(ApplicationTone));
            }
        }
    }

    public string ApplicationStatusText => ApplicationState.ToString();

    public StatusTone ApplicationTone => StatusTones.Of(ApplicationState);

    // ---- Phase 9: dashboard chrome (settings, theme, activity log) ----
    public RelayCommand OpenSettingsCommand { get; }

    public RelayCommand ToggleThemeCommand { get; }

    public RelayCommand ClearActivityCommand { get; }

    /// <summary>Opens the Diagnostics window (module health, performance, errors, statistics, report).</summary>
    public RelayCommand OpenDiagnosticsCommand { get; }

    /// <summary>Opens the screen calibration window (monster templates, HP/MP bars); saving there needs a restart.</summary>
    public RelayCommand OpenCalibrationCommand { get; }

    public bool IsDarkTheme => _theme.IsDark;

    public string ThemeToggleToolTip => _theme.IsDark ? "Switch to the light theme" : "Switch to the dark theme";

    // ---- Phase 2: Windows Integration ----
    public GameProcessSnapshot GameProcess
    {
        get => _gameProcess;
        private set
        {
            if (SetProperty(ref _gameProcess, value))
            {
                OnPropertyChanged(nameof(GameProcessText));
                OnPropertyChanged(nameof(GameProcessTone));
            }
        }
    }

    public string GameProcessText => GameStatusFormatter.FormatProcess(GameProcess);

    /// <summary>Game-instance selector, shown when several game processes are running (owned by the container).</summary>
    public ProcessSelectionViewModel ProcessSelection { get; }

    public StatusTone GameProcessTone => StatusTones.Of(GameProcess);

    public GameWindowSnapshot GameWindow
    {
        get => _gameWindow;
        private set
        {
            if (SetProperty(ref _gameWindow, value))
            {
                OnPropertyChanged(nameof(GameWindowText));
                OnPropertyChanged(nameof(GameWindowTone));
            }
        }
    }

    public string GameWindowText => GameStatusFormatter.FormatWindow(GameWindow);

    public StatusTone GameWindowTone => StatusTones.Of(GameWindow);

    // ---- Phase 3: Memory Inspection ----
    public MemoryInspectionSnapshot Memory
    {
        get => _memory;
        private set
        {
            if (SetProperty(ref _memory, value))
            {
                OnPropertyChanged(nameof(MemoryText));
                OnPropertyChanged(nameof(MemoryTone));
            }
        }
    }

    public string MemoryText => GameStatusFormatter.FormatMemory(Memory);

    public StatusTone MemoryTone => StatusTones.Of(Memory);

    // ---- Phase 4: centralized game state ----
    public GameState GameState
    {
        get => _gameState;
        private set
        {
            if (SetProperty(ref _gameState, value))
            {
                OnPropertyChanged(nameof(GameStateText));
                OnPropertyChanged(nameof(ScreenAnalysisText));
                OnPropertyChanged(nameof(ScreenAnalysisTone));
                OnPropertyChanged(nameof(GameStateIssuesText));
                OnPropertyChanged(nameof(GameStateTone));
            }
        }
    }

    public string GameStateText => GameStatusFormatter.FormatGameState(GameState);

    /// <summary>Supplementary screen analysis (HP/MP bars, death indicator): its reading, or why there is none.</summary>
    public string ScreenAnalysisText => GameStatusFormatter.FormatScreenAnalysis(GameState);

    public StatusTone ScreenAnalysisTone =>
        GameState.Verification.Overall == VerificationStatus.Mismatch ? StatusTone.Warning
        : GameState.Providers.FirstOrDefault(p => p.Kind == GameDataSourceKind.ScreenAnalysis) is { IsAvailable: true } ? StatusTone.Good
        : StatusTone.Inactive;

    public StatusTone GameStateTone => StatusTones.Of(GameState);

    /// <summary>Validation issues, one per line (shown as a tooltip).</summary>
    public string? GameStateIssuesText => GameState.Issues.Count == 0
        ? null
        : string.Join(Environment.NewLine, GameState.Issues.Select(i => $"{i.Severity}: {i.Subject}: {i.Message}"));

    // ---- Phase 5: detection and tracking ----
    public string MonstersText => GameStatusFormatter.FormatTracking(_tracking);

    public string DetectionText => GameStatusFormatter.FormatDetection(_detection);

    // ---- Phase 6–7: decision and hunting ----
    public HuntingSnapshot Hunting => _huntingSnapshot;

    public string HuntingStatusText => GameStatusFormatter.FormatHunting(_huntingSnapshot);

    public string HuntingReasonText => _huntingSnapshot.Reason;

    public StatusTone HuntingTone => StatusTones.Of(_huntingSnapshot);

    /// <summary>The hunting engine's target while a hunt runs; otherwise the decision advisor's recommendation.</summary>
    public string CurrentTargetText => IsHuntInProgress
        ? GameStatusFormatter.FormatHuntingTarget(_huntingSnapshot)
        : GameStatusFormatter.FormatDecision(_decision);

    public string? DecisionDetailText => IsHuntInProgress
        ? _huntingSnapshot.Reason
        : GameStatusFormatter.FormatDecisionDetail(_decision);

    public string KillCountText => _huntingSnapshot.Statistics.StartedAt is null
        ? NotAvailableText
        : _huntingSnapshot.Statistics.ConfirmedKills.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Probable kills (with the estimated total) and lost targets, shown next to the confirmed kill count;
    /// <c>null</c> when there are none, so the line collapses.
    /// </summary>
    public string? KillDetailText => _huntingSnapshot.Statistics is { StartedAt: not null } s && (s.ProbableKills > 0 || s.TargetsLost > 0)
        ? GameStatusFormatter.FormatKillDetail(s)
        : null;

    /// <summary>
    /// Confirmed kills per active hour (Module 10 statistics), e.g. "12.0/h"; null until a minute of active hunting
    /// (earlier rates are misleading: one kill in 10 s would read as 360/h).
    /// </summary>
    public string? KillRateText => _huntingSnapshot.Statistics.StartedAt is not null
        && _statistics.Current is { ConfirmedKillsPerHour: { } rate } report && report.ActiveTime >= MinimumRateTime
            ? rate.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "/h"
            : null;

    internal static TimeSpan MinimumRateTime { get; } = TimeSpan.FromMinutes(1);

    public string RuntimeDurationText => _huntingSnapshot.Statistics.StartedAt is null
        ? NotAvailableText
        : GameStatusFormatter.FormatDuration(_huntingSnapshot.Statistics.ActiveTimeAt(_timeProvider.GetUtcNow()));

    // ---- Phase 8: automation and controls ----
    public string AutomationText => GameStatusFormatter.FormatAutomation(_automationSnapshot);

    public string? AutomationDetailText => _automationSnapshot.Detail ?? _automationSnapshot.LastInput;

    public StatusTone AutomationTone => StatusTones.Of(_automationSnapshot);

    public RelayCommand StartCommand { get; }

    public RelayCommand PauseCommand { get; }

    public RelayCommand ResumeCommand { get; }

    public AsyncRelayCommand StopCommand { get; }

    /// <summary>Result of the last Start/Pause/Resume/Stop (e.g. why it was rejected).</summary>
    public string? ControlMessage
    {
        get => _controlMessage;
        private set => SetProperty(ref _controlMessage, value);
    }

    /// <summary>Shown permanently once settings were saved in this run: they only apply after a restart.</summary>
    public const string PendingRestartNotice = "Settings were saved but are not active yet: restart the application to apply them.";

    /// <summary><see cref="PendingRestartNotice"/> after a save; null otherwise.</summary>
    public string? PendingRestartText
    {
        get => _pendingRestartText;
        private set => SetProperty(ref _pendingRestartText, value);
    }

    public string HuntingControlsToolTip => HuntingControlsHint;

    private bool IsHuntInProgress => _huntingSnapshot.IsActive || _huntingSnapshot.State == HuntingState.Paused;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _runtimeTimer.Dispose();
        _applicationManager.StateChanged -= OnApplicationStateChanged;
        _activityFeed.EntryAdded -= OnActivityEntryAdded;
        _processMonitor.Changed -= OnGameProcessChanged;
        _windowTracker.Changed -= OnGameWindowChanged;
        _memoryInspector.Changed -= OnMemoryChanged;
        _gameStateProvider.Changed -= OnGameStateChanged;
        _detector.Changed -= OnDetectionChanged;
        _tracker.Changed -= OnTrackingChanged;
        _decisionAdvisor.Changed -= OnDecisionChanged;
        _hunting.Changed -= OnHuntingChanged;
        _automation.Changed -= OnAutomationChanged;
        _theme.Changed -= OnThemeChanged;
        _statistics.Changed -= OnStatisticsChanged;
    }

    private void OnStatisticsChanged(object? sender, EventArgs e) => _dispatcher.Post(() => OnPropertyChanged(nameof(KillRateText)));

    private void Report(HuntingCommandResult result) => ControlMessage = result.Message;

    // Services publish change events after releasing their lock, so two events can arrive out of order (e.g. a tick's
    // "Searching" after Stop's "Stopped"). Snapshots carry a Sequence: an event older than what is shown is ignored.
    private void OnAutomationChanged(object? sender, AutomationChangedEventArgs e) =>
        _dispatcher.Post(() =>
        {
            if (e.Current.Sequence <= _automationSnapshot.Sequence)
            {
                return;
            }

            _automationSnapshot = e.Current;
            OnPropertyChanged(nameof(AutomationText));
            OnPropertyChanged(nameof(AutomationDetailText));
            OnPropertyChanged(nameof(AutomationTone));
        });

    private void OnThemeChanged(object? sender, EventArgs e) =>
        _dispatcher.Post(() =>
        {
            OnPropertyChanged(nameof(IsDarkTheme));
            OnPropertyChanged(nameof(ThemeToggleToolTip));
        });

    private void OpenSettings()
    {
        if (_settingsDialog.ShowDialog())
        {
            ControlMessage = SettingsViewModel.RestartNotice;
            PendingRestartText = PendingRestartNotice; // Stays until the restart (ControlMessage is replaced by the next command).
        }
    }

    private void OnRuntimeTick()
    {
        if (!_disposed && _huntingSnapshot.IsActive)
        {
            _dispatcher.Post(() =>
            {
                OnPropertyChanged(nameof(RuntimeDurationText));
                OnPropertyChanged(nameof(KillRateText)); // The rate changes with active time too.
            });
        }
    }

    private void OnHuntingChanged(object? sender, HuntingChangedEventArgs e) =>
        _dispatcher.Post(() =>
        {
            if (e.Current.Sequence <= _huntingSnapshot.Sequence)
            {
                return;
            }

            _huntingSnapshot = e.Current;
            OnPropertyChanged(nameof(Hunting));
            OnPropertyChanged(nameof(HuntingStatusText));
            OnPropertyChanged(nameof(HuntingReasonText));
            OnPropertyChanged(nameof(HuntingTone));
            OnPropertyChanged(nameof(CurrentTargetText));
            OnPropertyChanged(nameof(DecisionDetailText));
            OnPropertyChanged(nameof(KillCountText));
            OnPropertyChanged(nameof(KillDetailText));
            OnPropertyChanged(nameof(RuntimeDurationText));
            StartCommand.RaiseCanExecuteChanged();
            PauseCommand.RaiseCanExecuteChanged();
            ResumeCommand.RaiseCanExecuteChanged();
            StopCommand.RaiseCanExecuteChanged();
        });

    private void OnDecisionChanged(object? sender, DecisionChangedEventArgs e) =>
        _dispatcher.Post(() =>
        {
            if (e.Current.Sequence <= _decision.Sequence)
            {
                return;
            }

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
            if (e.Current.Sequence <= _tracking.Sequence)
            {
                return;
            }

            _tracking = e.Current;
            OnPropertyChanged(nameof(MonstersText));
        });

    private void OnGameStateChanged(object? sender, GameStateChangedEventArgs e) =>
        _dispatcher.Post(() =>
        {
            if (e.Current.Sequence > _gameState.Sequence)
            {
                GameState = e.Current;
            }
        });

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
