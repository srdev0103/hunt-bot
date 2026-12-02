using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Tests.Fakes;
using LineageClassicHunter.App.Threading;
using LineageClassicHunter.App.ViewModels;
using LineageClassicHunter.Core.Configuration;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.App.Tests.ViewModels;

public sealed class DashboardViewModelTests
{
    private readonly FakeApplicationManager _manager = new();
    private readonly FakeActivityFeed _feed = new(capacity: 3);
    private readonly FakeProcessMonitor _processMonitor = new();
    private readonly FakeWindowTracker _windowTracker = new();
    private readonly FakeMemoryInspector _memoryInspector = new();
    private readonly FakeGameStateProvider _gameState = new();
    private readonly FakeMonsterDetector _detector = new();
    private readonly FakeMonsterTracker _tracker = new();
    private readonly FakeDecisionAdvisor _decision = new();
    private readonly FakeHuntingEngine _hunting = new();
    private readonly FrozenTimeProvider _time = new();
    private readonly FakeSessionController _session = new();
    private readonly FakeAutomationEngine _automation = new();
    private readonly FakeThemeService _theme = new();
    private readonly FakeSettingsDialog _settingsDialog = new();
    private ProcessSelectionViewModel? _processSelection;
    private readonly FakeDiagnosticsDialog _diagnosticsDialog = new();
    private readonly FakeCalibrationDialog _calibrationDialog = new();
    private readonly FakeStatisticsMonitor _statistics = new();

    private DashboardViewModel Create(IUiDispatcher? dispatcher = null) =>
        new(
            _manager,
            _feed,
            _processMonitor,
            _windowTracker,
            _memoryInspector,
            _gameState,
            _detector,
            _tracker,
            _decision,
            _hunting,
            _session,
            _automation,
            _theme,
            _settingsDialog,
            dispatcher ?? new ImmediateUiDispatcher(),
            _time,
            Options.Create(new ApplicationSettings { Title = "Test Title" }),
            _processSelection = new ProcessSelectionViewModel(_processMonitor, new FakeWindowCandidates(), _hunting, dispatcher ?? new ImmediateUiDispatcher()),
            _diagnosticsDialog,
            _statistics,
            _calibrationDialog);

    [Theory]
    [InlineData(HuntingState.Idle, true, false, false, false)]
    [InlineData(HuntingState.Searching, false, true, false, true)]
    [InlineData(HuntingState.Attacking, false, true, false, true)]
    [InlineData(HuntingState.Paused, false, false, true, true)]
    [InlineData(HuntingState.Error, false, false, false, true)]
    [InlineData(HuntingState.Stopped, true, false, false, false)]
    public void Controls_AreEnabledOnlyWhereValid(HuntingState state, bool start, bool pause, bool resume, bool stop)
    {
        using var vm = Create();

        _hunting.Publish(HuntingSnapshot.Initial with { Sequence = 1, State = state });

        Assert.Equal(start, vm.StartCommand.CanExecute(null));
        Assert.Equal(pause, vm.PauseCommand.CanExecute(null));
        Assert.Equal(resume, vm.ResumeCommand.CanExecute(null));
        Assert.Equal(stop, vm.StopCommand.CanExecute(null));
    }

    [Fact]
    public async Task Controls_GoThroughTheSessionController_AndShowTheResult()
    {
        using var vm = Create();
        var raised = 0;
        vm.StartCommand.CanExecuteChanged += (_, _) => raised++;

        _session.NextResult = HuntingCommandResult.Ok("Hunting started.");
        vm.StartCommand.Execute(null);
        Assert.Equal("Hunting started.", vm.ControlMessage);

        _hunting.Publish(HuntingSnapshot.Initial with { Sequence = 1, State = HuntingState.Searching });
        Assert.True(raised > 0); // Buttons refresh when the hunting state changes.

        vm.PauseCommand.Execute(null);
        _hunting.Publish(HuntingSnapshot.Initial with { Sequence = 2, State = HuntingState.Paused, ResumeState = HuntingState.Searching });
        vm.ResumeCommand.Execute(null);
        _session.NextResult = HuntingCommandResult.Rejected("Hunting is not running.");
        await vm.StopCommand.ExecuteAsync();

        Assert.Equal(["Start", "Pause", "Resume", "Stop"], _session.Calls);
        Assert.Equal("Hunting is not running.", vm.ControlMessage);
    }

    [Fact]
    public void AutomationRow_FollowsTheAutomationEngine()
    {
        using var vm = Create();
        Assert.Equal("Idle", vm.AutomationText);

        _automation.Publish(AutomationSnapshot.Initial with { Sequence = 1, Status = AutomationStatus.WaitingForWindow, Detail = "click the game" });
        Assert.Equal("Waiting for the game window", vm.AutomationText);
        Assert.Equal("click the game", vm.AutomationDetailText);

        _automation.Publish(AutomationSnapshot.Initial with { Sequence = 2, Status = AutomationStatus.Executing, LastInput = "Attack click (1, 2)", InputsSent = 3 });
        Assert.Equal("Executing · Attack click (1, 2) · 3 input(s)", vm.AutomationText);
    }

    [Fact]
    public void Hunting_ShowsStateKillsRuntime_AndTheHuntTargetWhileRunning()
    {
        using var vm = Create();
        Assert.Equal("Idle", vm.HuntingStatusText);
        Assert.Equal(DashboardViewModel.NotAvailableText, vm.KillCountText);
        Assert.Equal(DashboardViewModel.NotAvailableText, vm.RuntimeDurationText);

        var orc = new TrackedMonster(7, 107, "Orc", new WorldPosition(1, 1), WorldVelocity.Zero, 1, true, TrackSources.GameState, _time.Now, _time.Now, 0, 1);
        var started = _time.Now;
        _hunting.Publish(HuntingSnapshot.Initial with
        {
            Sequence = 1,
            State = HuntingState.Attacking,
            Target = orc,
            LastCommand = new HuntingCommand(HuntingCommandKind.Execute, DecisionAction.Attack, orc, "in range", started),
            Reason = "Target in attack range.",
            Statistics = new HuntingStatistics(started, 3, 4, TimeSpan.FromSeconds(50), started),
        });
        _time.Now = started.AddSeconds(25);

        Assert.Equal("Attacking", vm.HuntingStatusText);
        Assert.Equal("3", vm.KillCountText);
        Assert.Null(vm.KillDetailText); // No probable kills or lost targets: the detail line collapses.
        Assert.Equal("1:15", vm.RuntimeDurationText);
        Assert.Equal("Orc #7 · Attack", vm.CurrentTargetText); // The hunt's target replaces the advisory one.
        Assert.Equal("Target in attack range.", vm.HuntingReasonText);

        _hunting.Publish(_hunting.Current with { State = HuntingState.Paused, ResumeState = HuntingState.Attacking });
        Assert.Equal("Paused (was Attacking)", vm.HuntingStatusText);

        _hunting.Publish(_hunting.Current with { State = HuntingState.Error, ErrorKind = HuntingErrorKind.PlayerDead, Reason = "The player died." });
        Assert.Equal("Error (PlayerDead): The player died.", vm.HuntingStatusText);
    }

    [Fact]
    public void KillCounter_ShowsConfirmedKills_WithProbableAndLostSeparately()
    {
        using var vm = Create();
        var started = _time.Now;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _hunting.Publish(HuntingSnapshot.Initial with
        {
            Sequence = 1,
            State = HuntingState.Searching,
            Statistics = new HuntingStatistics(started, 12, 20, TimeSpan.Zero, started, ProbableKills: 3, TargetsLost: 2),
        });

        Assert.Equal("12", vm.KillCountText); // Confirmed only.
        Assert.Equal("+3 probable (≈15 estimated) · 2 lost", vm.KillDetailText);
        Assert.Contains(nameof(DashboardViewModel.KillDetailText), changed);

        _hunting.Publish(_hunting.Current with { Statistics = _hunting.Current.Statistics with { ProbableKills = 0 } });
        Assert.Equal("2 lost", vm.KillDetailText);

        _hunting.Publish(_hunting.Current with { Statistics = _hunting.Current.Statistics with { TargetsAbandoned = 4 } });
        Assert.Equal("2 lost · 4 abandoned", vm.KillDetailText);
    }

    [Fact]
    public void ALateOlderHuntingEvent_DoesNotOverwriteTheNewerState()
    {
        using var vm = Create();
        var searching = HuntingSnapshot.Initial with { Sequence = 4, State = HuntingState.Searching };
        _hunting.Publish(HuntingSnapshot.Initial with { Sequence = 5, State = HuntingState.Stopped });

        _hunting.Deliver(searching); // A tick's event that was committed before Stop but delivered after it.

        Assert.Equal("Stopped", vm.HuntingStatusText);
        Assert.True(vm.StartCommand.CanExecute(null));
        Assert.False(vm.StopCommand.CanExecute(null));
    }

    [Fact]
    public void ScreenAnalysis_IsShownWithItsReading_AndScreenHpAsAPercentage()
    {
        using var vm = Create();
        Assert.Equal(GameStatusFormatter.CheckingText, vm.ScreenAnalysisText);

        _gameState.Publish(GameState.Initial with
        {
            Status = GameStateStatus.Ready,
            Player = new PlayerState { Hp = 73, MaxHp = 100 },
            Providers = [new ProviderStatus("Screen analysis", GameDataSourceKind.ScreenAnalysis, true, "HP 73 %, MP 40 %")],
            ValueSources = new PlayerValueSources(GameDataSourceKind.ScreenAnalysis, GameDataSourceKind.ScreenAnalysis, null),
        });

        Assert.Equal("Ready · HP 73 % (screen)", vm.GameStateText);
        Assert.Equal("HP 73 %, MP 40 %", vm.ScreenAnalysisText);
        Assert.Equal(StatusTone.Good, vm.ScreenAnalysisTone);

        _gameState.Publish(_gameState.Current with
        {
            Player = new PlayerState { Hp = 800, MaxHp = 1000 },
            Providers = [new ProviderStatus("Screen analysis", GameDataSourceKind.ScreenAnalysis, false, "No bars or indicators configured (ScreenAnalysis:Bars / Indicators).")],
            ValueSources = new PlayerValueSources(GameDataSourceKind.Memory, null, null),
        });

        Assert.Equal("Ready · HP 800/1000", vm.GameStateText);
        Assert.StartsWith("No bars or indicators configured", vm.ScreenAnalysisText, StringComparison.Ordinal);
        Assert.Equal(StatusTone.Inactive, vm.ScreenAnalysisTone);
    }

    [Fact]
    public void ScreenAnalysisRow_ShowsTheVisualVerification()
    {
        using var vm = Create();
        var screen = new ProviderStatus("Screen analysis", GameDataSourceKind.ScreenAnalysis, true, "HP 30 %");
        var verified = new VisualVerification(new FactVerification(VerificationStatus.Verified, "memory 31% vs screen 30%"), FactVerification.NotPossible, FactVerification.NotPossible);

        _gameState.Publish(GameState.Initial with { Status = GameStateStatus.Ready, Providers = [screen], Verification = verified });
        Assert.Equal("HP 30 % · memory verified", vm.ScreenAnalysisText);
        Assert.Equal(StatusTone.Good, vm.ScreenAnalysisTone);

        _gameState.Publish(_gameState.Current with { Verification = verified with { Hp = new FactVerification(VerificationStatus.Mismatch, "memory 95% vs screen 30%") } });
        Assert.Equal("HP 30 % · mismatch with memory: HP (memory 95% vs screen 30%)", vm.ScreenAnalysisText);
        Assert.Equal(StatusTone.Warning, vm.ScreenAnalysisTone);
        Assert.Equal(StatusTone.Warning, vm.GameStateTone); // Ready, but a memory offset is probably wrong.
    }

    [Fact]
    public void DiagnosticsButton_OpensTheDiagnosticsWindow()
    {
        using var vm = Create();

        vm.OpenDiagnosticsCommand.Execute(null);

        Assert.Equal(1, _diagnosticsDialog.Shown);
    }

    [Fact]
    public void KillRate_IsShownAfterAMinuteOfActiveHunting_AndFollowsTheStatistics()
    {
        using var vm = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        _hunting.Publish(HuntingSnapshot.Initial with { Sequence = 1, State = HuntingState.Attacking, Statistics = HuntingStatistics.Empty with { StartedAt = _time.Now } });

        _statistics.Publish(HuntingStatisticsReport.Empty with { ActiveTime = TimeSpan.FromSeconds(20), ConfirmedKills = 1 });
        Assert.Null(vm.KillRateText); // 180/h after 20 s would be misleading.

        _statistics.Publish(HuntingStatisticsReport.Empty with { ActiveTime = TimeSpan.FromMinutes(30), ConfirmedKills = 6 });
        Assert.Equal("12.0/h", vm.KillRateText);
        Assert.Contains(nameof(DashboardViewModel.KillRateText), changed);
    }

    [Fact]
    public void GameStatus_InitiallyChecking_ThenFollowsWindowsIntegration()
    {
        using var vm = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.Equal(GameStatusFormatter.CheckingText, vm.GameProcessText);
        Assert.Equal(GameStatusFormatter.CheckingText, vm.GameWindowText);

        _processMonitor.Publish(new GameProcessSnapshot(GameProcessStatus.NotRunning, null, [], null));
        _windowTracker.Publish(new GameWindowSnapshot(GameWindowStatus.NoProcess, null, null));

        Assert.Equal("Not running", vm.GameProcessText);
        Assert.Equal(DashboardViewModel.NotAvailableText, vm.GameWindowText);
        Assert.Contains(nameof(DashboardViewModel.GameProcessText), changed);
        Assert.Contains(nameof(DashboardViewModel.GameWindowText), changed);
    }

    [Fact]
    public void MemoryStatus_FollowsMemoryInspector()
    {
        using var vm = Create();
        Assert.Equal(GameStatusFormatter.CheckingText, vm.MemoryText);

        _memoryInspector.Publish(new MemoryInspectionSnapshot(MemoryInspectionStatus.AccessDenied, 100, ProcessBitness.Bit64, [], "denied"));

        Assert.Equal("Access denied", vm.MemoryText);
        Assert.Equal("denied", vm.Memory.Detail);
    }

    [Fact]
    public void GameState_FollowsProvider_AndExposesIssues()
    {
        using var vm = Create();
        Assert.Equal(GameStatusFormatter.CheckingText, vm.GameStateText);
        Assert.Null(vm.GameStateIssuesText);

        _gameState.Publish(GameState.Initial with
        {
            Sequence = 1,
            Status = GameStateStatus.Partial,
            Player = new PlayerState { Hp = 50, MaxHp = 100 },
            Issues = [new StateValidationIssue(ValidationSeverity.Warning, "Window", "not found")],
        });

        Assert.Equal("Partial · HP 50/100 · 1 issue(s)", vm.GameStateText);
        Assert.Equal("Warning: Window: not found", vm.GameStateIssuesText);
    }

    [Fact]
    public void Monsters_FollowTrackerAndDetector()
    {
        using var vm = Create();
        Assert.Equal(DashboardViewModel.NotAvailableText, vm.MonstersText);

        var now = DateTimeOffset.UnixEpoch;
        _tracker.Publish(new TrackingSnapshot(1, now,
        [
            new TrackedMonster(1, 501, "Orc", new WorldPosition(1, 1), WorldVelocity.Zero, 1, true, TrackSources.GameState | TrackSources.Visual, now, now, 0, 1),
            new TrackedMonster(2, null, "Skeleton", new WorldPosition(2, 2), WorldVelocity.Zero, null, true, TrackSources.Visual, now, now, 0, 0.9),
        ]));
        _detector.Publish(new DetectionSnapshot(DetectionStatus.NoWindow, 0, now, [], TimeSpan.Zero, "minimized"));

        Assert.Equal("2 tracked · 1 game state · 2 visual", vm.MonstersText);
        Assert.Equal("Detection: NoWindow. minimized", vm.DetectionText);
    }

    [Fact]
    public void CurrentTarget_ShowsTheAdvisoryDecision()
    {
        using var vm = Create();
        var now = DateTimeOffset.UnixEpoch;
        var orc = new TrackedMonster(3, 503, "Orc", new WorldPosition(1, 1), WorldVelocity.Zero, 0.5, true, TrackSources.GameState, now, now, 0, 1);

        _decision.Publish(new DecisionSnapshot(1, now, new DecisionResult(
            DecisionAction.Approach, orc, 4.25, TargetChange.Acquired, "Target out of attack range.",
            [new CandidateEvaluation(3, "Orc", 4.25, 1.25, true, null), new CandidateEvaluation(4, "Imp", null, null, false, "on another map")],
            DecisionMemory.Empty)));

        Assert.Equal("Orc #3 · 4.3 tiles · Approach (advisory)", vm.CurrentTargetText);
        Assert.Contains("Target out of attack range.", vm.DecisionDetailText, StringComparison.Ordinal);
        Assert.Contains("#4 Imp: rejected (on another map)", vm.DecisionDetailText, StringComparison.Ordinal);

        _decision.Publish(new DecisionSnapshot(2, now, new DecisionResult(DecisionAction.Rest, null, null, TargetChange.None, "HP low.", [], DecisionMemory.Empty)));
        Assert.Equal("Rest (advisory)", vm.CurrentTargetText);
    }

    [Fact]
    public void GameStatusChanges_AreMarshalledThroughDispatcher()
    {
        var dispatcher = new QueuedUiDispatcher();
        using var vm = Create(dispatcher);

        _processMonitor.Publish(new GameProcessSnapshot(GameProcessStatus.NotConfigured, null, [], null));
        Assert.Equal(GameStatusFormatter.CheckingText, vm.GameProcessText);

        dispatcher.RunAll();
        Assert.Equal("Not configured", vm.GameProcessText);
    }

    [Fact]
    public void Constructor_ReflectsCurrentApplicationStateAndTitle()
    {
        _manager.Transition(ApplicationState.Starting);

        using var vm = Create();

        Assert.Equal("Test Title", vm.Title);
        Assert.Equal(ApplicationState.Starting, vm.ApplicationState);
        Assert.Equal("Starting", vm.ApplicationStatusText);
    }

    [Fact]
    public void ApplicationStateChange_UpdatesStateAndRaisesPropertyChanged()
    {
        using var vm = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _manager.Transition(ApplicationState.Starting);
        _manager.Transition(ApplicationState.Running);

        Assert.Equal(ApplicationState.Running, vm.ApplicationState);
        Assert.Equal("Running", vm.ApplicationStatusText);
        Assert.Contains(nameof(DashboardViewModel.ApplicationState), changed);
        Assert.Contains(nameof(DashboardViewModel.ApplicationStatusText), changed);
    }

    [Fact]
    public void ApplicationStateChange_IsMarshalledThroughDispatcher()
    {
        var dispatcher = new QueuedUiDispatcher();
        using var vm = Create(dispatcher);

        _manager.Transition(ApplicationState.Starting);
        Assert.Equal(ApplicationState.Created, vm.ApplicationState);

        dispatcher.RunAll();
        Assert.Equal(ApplicationState.Starting, vm.ApplicationState);
    }

    [Fact]
    public void Constructor_LoadsExistingActivityNewestFirst()
    {
        _feed.Seed("one");
        _feed.Seed("two");

        using var vm = Create();

        Assert.Equal(["two", "one"], vm.RecentActivity.Select(e => e.Message));
    }

    [Fact]
    public void NewActivity_IsInsertedAtTop_AndTrimmedToCapacity()
    {
        using var vm = Create();

        _feed.Publish("1");
        _feed.Publish("2");
        _feed.Publish("3");
        _feed.Publish("4");

        Assert.Equal(["4", "3", "2"], vm.RecentActivity.Select(e => e.Message));
    }

    [Fact]
    public void ActivityRaisedForSnapshotEntry_IsNotDuplicated()
    {
        // Simulates an entry that is both in the initial snapshot and delivered by the event
        // (it was added between subscription and snapshot).
        var dispatcher = new QueuedUiDispatcher();
        var raced = _feed.Seed("raced");
        using var vm = Create(dispatcher);

        _feed.Raise(raced);
        dispatcher.RunAll();

        Assert.Single(vm.RecentActivity);
    }

    [Fact]
    public void Dispose_UnsubscribesFromServices()
    {
        var vm = Create();
        Assert.True(_manager.HasSubscribers);
        Assert.True(_feed.HasSubscribers);
        Assert.True(_processMonitor.HasSubscribers);
        Assert.True(_windowTracker.HasSubscribers);
        Assert.True(_memoryInspector.HasSubscribers);
        Assert.True(_gameState.HasSubscribers);
        Assert.True(_detector.HasSubscribers && _tracker.HasSubscribers && _decision.HasSubscribers && _hunting.HasSubscribers && _automation.HasSubscribers);
        Assert.True(_theme.HasSubscribers);

        vm.Dispose();
        vm.Dispose(); // idempotent
        _processSelection!.Dispose(); // The selector is owned by the container, not by the dashboard; it unsubscribes itself.
        Assert.False(_theme.HasSubscribers);

        Assert.False(_manager.HasSubscribers);
        Assert.False(_feed.HasSubscribers);
        Assert.False(_processMonitor.HasSubscribers);
        Assert.False(_windowTracker.HasSubscribers);
        Assert.False(_memoryInspector.HasSubscribers);
        Assert.False(_gameState.HasSubscribers);
        Assert.False(_detector.HasSubscribers || _tracker.HasSubscribers || _decision.HasSubscribers || _hunting.HasSubscribers || _automation.HasSubscribers);
        Assert.False(_statistics.HasSubscribers);
    }

    [Fact]
    public void StatusIndicators_FollowTheirServices()
    {
        using var vm = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.All(
            new[] { vm.ApplicationTone, vm.GameProcessTone, vm.GameWindowTone, vm.MemoryTone, vm.GameStateTone, vm.HuntingTone, vm.AutomationTone },
            tone => Assert.Equal(StatusTone.Inactive, tone));

        _manager.Transition(ApplicationState.Running);
        _processMonitor.Publish(new GameProcessSnapshot(GameProcessStatus.NotConfigured, null, [], null));
        _windowTracker.Publish(new GameWindowSnapshot(GameWindowStatus.Error, null, "boom"));
        _memoryInspector.Publish(new MemoryInspectionSnapshot(MemoryInspectionStatus.AccessDenied, 1, ProcessBitness.Bit64, [], null));
        _gameState.Publish(GameState.Initial with { Sequence = 1, Status = GameStateStatus.Ready });
        _hunting.Publish(HuntingSnapshot.Initial with { Sequence = 1, State = HuntingState.Paused });
        _automation.Publish(AutomationSnapshot.Initial with { Sequence = 1, Status = AutomationStatus.Executing });

        Assert.Equal(StatusTone.Good, vm.ApplicationTone);
        Assert.Equal(StatusTone.Warning, vm.GameProcessTone);
        Assert.Equal(StatusTone.Error, vm.GameWindowTone);
        Assert.Equal(StatusTone.Error, vm.MemoryTone);
        Assert.Equal(StatusTone.Good, vm.GameStateTone);
        Assert.Equal(StatusTone.Warning, vm.HuntingTone);
        Assert.Equal(StatusTone.Good, vm.AutomationTone);
        Assert.Superset(
            new HashSet<string?>
            {
                nameof(vm.ApplicationTone), nameof(vm.GameProcessTone), nameof(vm.GameWindowTone), nameof(vm.MemoryTone),
                nameof(vm.GameStateTone), nameof(vm.HuntingTone), nameof(vm.AutomationTone),
            },
            changed.ToHashSet());
    }

    [Fact]
    public void ThemeToggle_SwitchesBetweenLightAndDark_AndRefreshesTheButton()
    {
        using var vm = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.False(vm.IsDarkTheme);
        Assert.Equal("Switch to the dark theme", vm.ThemeToggleToolTip);

        vm.ToggleThemeCommand.Execute(null);
        Assert.True(vm.IsDarkTheme);
        Assert.Equal("Switch to the light theme", vm.ThemeToggleToolTip);
        Assert.Contains(nameof(vm.IsDarkTheme), changed);

        vm.ToggleThemeCommand.Execute(null);
        Assert.Equal([AppTheme.Dark, AppTheme.Light], _theme.Applied);
    }

    [Fact]
    public void Settings_OpensTheDialog_AndExplainsThatARestartIsNeededAfterSaving()
    {
        using var vm = Create();

        vm.OpenSettingsCommand.Execute(null); // Cancelled.
        Assert.Null(vm.ControlMessage);

        _settingsDialog.Result = true;
        vm.OpenSettingsCommand.Execute(null);

        Assert.Equal(2, _settingsDialog.Shown);
        Assert.Equal(SettingsViewModel.RestartNotice, vm.ControlMessage);
    }

    [Fact]
    public void AfterSavingSettings_TheRestartNotice_StaysWhenAHuntCommandReplacesTheControlMessage()
    {
        using var vm = Create();
        Assert.Null(vm.PendingRestartText);

        _settingsDialog.Result = true;
        vm.OpenSettingsCommand.Execute(null);
        _session.NextResult = HuntingCommandResult.Ok("Hunting started.");
        vm.StartCommand.Execute(null);

        Assert.Equal("Hunting started.", vm.ControlMessage);
        Assert.Equal(DashboardViewModel.PendingRestartNotice, vm.PendingRestartText);
    }

    [Fact]
    public void Calibration_OpensTheWindow_AndASaveThereShowsTheRestartNotice()
    {
        using var vm = Create();

        vm.OpenCalibrationCommand.Execute(null);
        Assert.Equal(1, _calibrationDialog.Shown);
        Assert.Null(vm.PendingRestartText);

        _calibrationDialog.OnSaved!();

        Assert.Equal(DashboardViewModel.PendingRestartNotice, vm.PendingRestartText);
    }

    [Fact]
    public void AnAssumedScreenOnlyPosition_IsShownInTheGameStateRow()
    {
        using var vm = Create();

        _gameState.Publish(GameState.Initial with
        {
            Sequence = 1,
            Status = GameStateStatus.Partial,
            Player = new PlayerState { Position = PlayerRelative.Origin },
            ValueSources = new PlayerValueSources(null, null, GameDataSourceKind.PlayerRelative),
        });

        Assert.Equal("Partial · screen-only position", vm.GameStateText);
    }

    [Fact]
    public void ClearActivity_EmptiesTheList_AndNewEntriesStillArrive()
    {
        _feed.Seed("old");
        using var vm = Create();

        vm.ClearActivityCommand.Execute(null);
        Assert.Empty(vm.RecentActivity);

        _feed.Publish("new");
        Assert.Equal(["new"], vm.RecentActivity.Select(e => e.Message));
    }

    [Fact]
    public void BeforeAnyHunt_NoStatistics_OnlyStartIsAvailable()
    {
        using var vm = Create();

        Assert.Equal("Idle", vm.HuntingStatusText);
        Assert.Equal(DashboardViewModel.NotAvailableText, vm.CurrentTargetText);
        Assert.Equal(DashboardViewModel.NotAvailableText, vm.KillCountText);
        Assert.Equal(DashboardViewModel.NotAvailableText, vm.RuntimeDurationText);
        Assert.True(vm.StartCommand.CanExecute(null));
        Assert.False(vm.StopCommand.CanExecute(null));
        Assert.Contains("game window", vm.HuntingControlsToolTip, StringComparison.Ordinal);
    }
}
