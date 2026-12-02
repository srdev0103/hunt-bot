using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Monitoring.Configuration;
using LineageClassicHunter.Monitoring.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static LineageClassicHunter.Monitoring.Tests.T;

namespace LineageClassicHunter.Monitoring.Tests;

public sealed class ActivityLoggerTests
{
    [Fact]
    public void Record_LogsUnderTheActivityCategory_WithKindAndTargetAsStructuredProperties()
    {
        using var capture = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(capture).SetMinimumLevel(LogLevel.Trace));
        var logger = new ActivityLogger(Settings(), factory);

        logger.Record(new ActivityRecord(T0, ActivityKind.ConfirmedKill, ActivityLevel.Information, "Killed Orc #7 (confirmed).", 7, "Orc"));
        logger.Record(new ActivityRecord(T0, ActivityKind.InputBlocked, ActivityLevel.Warning, "Input blocked: denied"));

        Assert.Equal(2, capture.Entries.Count);
        var kill = capture.Entries[0];
        Assert.Equal((ActivityLogger.LogCategory, LogLevel.Information, "Killed Orc #7 (confirmed)."), (kill.Category, kill.Level, kill.Message));
        Assert.Equal("ConfirmedKill", kill.Scope["ActivityKind"]);
        Assert.Equal(7L, kill.Scope["TargetTrackId"]);
        Assert.Equal("Orc", kill.Scope["TargetName"]);
        Assert.Equal(LogLevel.Warning, capture.Entries[1].Level);
    }

    [Fact]
    public void KeepsTheMostRecentRecords_OldestFirst_AndRaisesRecorded()
    {
        var logger = new ActivityLogger(Settings(activity: 2), NullLoggerFactory.Instance);
        var raised = new List<ActivityRecord>();
        logger.Recorded += (_, r) => raised.Add(r);

        for (var i = 1; i <= 3; i++)
        {
            logger.Record(new ActivityRecord(T0.AddSeconds(i), ActivityKind.HealingUsed, ActivityLevel.Information, $"heal {i}"));
        }

        Assert.Equal(2, logger.Capacity);
        Assert.Equal(["heal 2", "heal 3"], logger.GetRecent().Select(r => r.Message));
        Assert.Equal(3, raised.Count);
    }

    [Fact]
    public void FailingSubscriber_IsIsolated()
    {
        var logger = new ActivityLogger(Settings(), NullLoggerFactory.Instance);
        var second = 0;
        logger.Recorded += (_, _) => throw new InvalidOperationException("subscriber");
        logger.Recorded += (_, _) => second++;

        logger.Record(new ActivityRecord(T0, ActivityKind.SessionStarted, ActivityLevel.Information, "Hunting started."));

        Assert.Equal(1, second);
        Assert.Single(logger.GetRecent());
    }
}

public sealed class HuntingActivityObserverTests
{
    private static List<ActivityRecord> Describe(HuntingSnapshot previous, HuntingSnapshot current, params HuntingTransition[] transitions) =>
        [.. HuntingActivityObserver.Describe(new HuntingChangedEventArgs(previous, current, transitions), T0)];

    [Fact]
    public void LifecycleTransitions_BecomeSessionAndErrorRecords()
    {
        var idle = HuntingSnapshot.Initial;
        var searching = Snapshot(HuntingState.Searching, Stats(T0));
        var error = Snapshot(HuntingState.Error, Stats(T0), error: HuntingErrorKind.GameUnavailable);

        Assert.Equal(ActivityKind.SessionStarted, Assert.Single(Describe(idle, searching, Move(HuntingState.Idle, HuntingState.Searching, T0))).Kind);
        Assert.Equal(ActivityKind.SessionPaused, Assert.Single(Describe(searching, searching, Move(HuntingState.Attacking, HuntingState.Paused, T0))).Kind);
        Assert.Equal(ActivityKind.SessionResumed, Assert.Single(Describe(searching, searching, Move(HuntingState.Paused, HuntingState.Attacking, T0))).Kind);
        var stopped = Assert.Single(Describe(searching, searching, Move(HuntingState.Paused, HuntingState.Stopped, T0, "Stopped by the user.")));
        Assert.Equal((ActivityKind.SessionStopped, "Hunting stopped: Stopped by the user."), (stopped.Kind, stopped.Message));

        var entered = Assert.Single(Describe(searching, error, Move(HuntingState.Attacking, HuntingState.Error, T0, "Game state is unavailable.")));
        Assert.Equal((ActivityKind.ErrorEntered, ActivityLevel.Warning), (entered.Kind, entered.Level));
        Assert.Contains("GameUnavailable", entered.Message, StringComparison.Ordinal);
        Assert.Equal(ActivityKind.ErrorRecovered, Assert.Single(Describe(error, searching, Move(HuntingState.Error, HuntingState.Searching, T0, "Automatic recovery attempt 1 of 3."))).Kind);
    }

    [Fact]
    public void CounterChanges_BecomeOutcomeRecords_ForTheTargetThatEnded()
    {
        var orc = Monster(7);
        var before = Snapshot(HuntingState.Attacking, Stats(T0, acquired: 1), orc);

        var confirmed = Assert.Single(Describe(before, Snapshot(HuntingState.Recovery, Stats(T0, confirmed: 1, acquired: 1))));
        Assert.Equal((ActivityKind.ConfirmedKill, 7L, "Orc"), (confirmed.Kind, confirmed.TargetTrackId, confirmed.TargetName));
        Assert.Contains("Killed Orc #7", confirmed.Message, StringComparison.Ordinal);

        var probable = Assert.Single(Describe(before, Snapshot(HuntingState.Recovery, Stats(T0, acquired: 1, probable: 1))));
        Assert.Equal(ActivityKind.ProbableKill, probable.Kind);
        Assert.Contains("not confirmed", probable.Message, StringComparison.Ordinal);

        var lost = Assert.Single(Describe(before, Snapshot(HuntingState.Searching, Stats(T0, acquired: 1, lost: 1))));
        Assert.Equal(ActivityKind.TargetLost, lost.Kind);
    }

    [Fact]
    public void NewTargets_AreAcquired_SwitchedOrAcquiredAfterAKill()
    {
        var orc = Monster(1);
        var goblin = Monster(2, "Goblin");
        var none = Snapshot(HuntingState.Searching, Stats(T0));

        var acquired = Assert.Single(Describe(none, Snapshot(HuntingState.Targeting, Stats(T0, acquired: 1), orc)));
        Assert.Equal((ActivityKind.TargetAcquired, 1L), (acquired.Kind, acquired.TargetTrackId));

        var engaged = Snapshot(HuntingState.Attacking, Stats(T0, acquired: 1), orc);
        var switched = Assert.Single(Describe(engaged, Snapshot(HuntingState.Targeting, Stats(T0, acquired: 2), goblin)));
        Assert.Equal((ActivityKind.TargetSwitched, 2L), (switched.Kind, switched.TargetTrackId));
        Assert.Equal("Switched from Orc #1 to Goblin #2.", switched.Message);

        // A kill and the next target in the same step: the kill first, then an acquisition (not a "switch").
        var both = Describe(engaged, Snapshot(HuntingState.Recovery, Stats(T0, confirmed: 1, acquired: 2), goblin));
        Assert.Equal([ActivityKind.ConfirmedKill, ActivityKind.TargetAcquired], both.Select(r => r.Kind));
    }

    [Fact]
    public void ATargetDroppedWhileAlive_IsAbandoned_WithTheEnginesReason_ButNotOnStopPauseOrError()
    {
        var engaged = Snapshot(HuntingState.Attacking, Stats(T0, acquired: 1), Monster(1));

        var abandoned = Assert.Single(Describe(engaged, Snapshot(HuntingState.Searching, Stats(T0, acquired: 1), reason: "Target abandoned: no progress for 8 s.")));
        Assert.Equal(ActivityKind.TargetAbandoned, abandoned.Kind);
        Assert.Equal("Gave up Orc #1: Target abandoned: no progress for 8 s.", abandoned.Message);

        Assert.Empty(Describe(engaged, Snapshot(HuntingState.Stopped, Stats(T0, acquired: 1))));
        Assert.Empty(Describe(engaged, Snapshot(HuntingState.Error, Stats(T0, acquired: 1))));
    }

    [Fact]
    public void ANewSession_DoesNotTurnTheCounterResetIntoRecords()
    {
        var last = Snapshot(HuntingState.Stopped, Stats(T0, confirmed: 5, acquired: 6));
        var fresh = Snapshot(HuntingState.Searching, Stats(T0.AddMinutes(5)));

        var records = Describe(last, fresh, Move(HuntingState.Stopped, HuntingState.Searching, T0.AddMinutes(5)));

        Assert.Equal([ActivityKind.SessionStarted], records.Select(r => r.Kind));
    }

    [Theory]
    [InlineData(DecisionAction.UseHealing, ActivityKind.HealingUsed)]
    [InlineData(DecisionAction.Rest, ActivityKind.RestStarted)]
    public void KeyPressesForHealingAndRest_AreRecorded(DecisionAction action, ActivityKind expected)
    {
        var before = AutomationSnapshot.Initial with { Command = FakeAutomationEngine.Command(action) };
        var after = before with { InputsSent = 1, LastInput = "Heal key F5" };

        var record = Assert.Single(HuntingActivityObserver.Describe(new AutomationChangedEventArgs(before, after), T0));

        Assert.Equal(expected, record.Kind);
    }

    [Fact]
    public void OtherInputs_AreNotActivity_ButBlockedInputIsAWarning()
    {
        var attacking = AutomationSnapshot.Initial with { Command = FakeAutomationEngine.Command(DecisionAction.Attack), Status = AutomationStatus.Executing };
        Assert.Empty(HuntingActivityObserver.Describe(new AutomationChangedEventArgs(attacking, attacking with { InputsSent = 1 }), T0));

        var faulted = attacking with { Status = AutomationStatus.Faulted, Detail = "Windows rejected the input." };
        var blocked = Assert.Single(HuntingActivityObserver.Describe(new AutomationChangedEventArgs(attacking, faulted), T0));
        Assert.Equal((ActivityKind.InputBlocked, ActivityLevel.Warning), (blocked.Kind, blocked.Level));
        Assert.Empty(HuntingActivityObserver.Describe(new AutomationChangedEventArgs(faulted, faulted with { Sequence = 9 }), T0)); // Once.
    }

    [Fact]
    public void VerificationEnteringAndLeavingAMismatch_IsRecordedOnce()
    {
        var verified = new VisualVerification(new FactVerification(VerificationStatus.Verified, "memory 80% vs screen 79%"), FactVerification.NotPossible, FactVerification.NotPossible);
        var mismatch = verified with { Hp = new FactVerification(VerificationStatus.Mismatch, "memory 95% vs screen 30%") };

        var entered = HuntingActivityObserver.DescribeVerification(verified, mismatch, T0);
        Assert.Equal((ActivityKind.VerificationMismatch, ActivityLevel.Warning), (entered!.Kind, entered.Level));
        Assert.Contains("HP: memory 95% vs screen 30%", entered.Message, StringComparison.Ordinal);

        Assert.Null(HuntingActivityObserver.DescribeVerification(mismatch, mismatch, T0)); // Still mismatching: once.
        Assert.Equal(ActivityKind.VerificationRestored, HuntingActivityObserver.DescribeVerification(mismatch, verified, T0)!.Kind);
        Assert.Null(HuntingActivityObserver.DescribeVerification(VisualVerification.NotPossible, verified, T0));
    }

    [Fact]
    public void ObservesTheModulesWhileStarted_AndReportsGameConnection()
    {
        var activity = new RecordingActivityLogger();
        var hunting = new FakeHuntingEngine();
        var automation = new FakeAutomationEngine();
        var gameState = new FakeGameStateProvider();
        using var observer = new HuntingActivityObserver(activity, hunting, automation, gameState, new ManualTimeProvider(), NullLogger<HuntingActivityObserver>.Instance);

        observer.Start();
        gameState.Publish(GameStateStatus.Partial);
        gameState.Publish(GameStateStatus.Ready); // Not a connection change.
        gameState.Publish(GameStateStatus.Unavailable);
        hunting.Publish(Snapshot(HuntingState.Searching, Stats(T0)), Move(HuntingState.Idle, HuntingState.Searching, T0));

        Assert.Equal([ActivityKind.GameConnected, ActivityKind.GameDisconnected, ActivityKind.SessionStarted], activity.Records.Select(r => r.Kind));

        observer.Stop();
        Assert.False(hunting.HasSubscribers || automation.HasSubscribers || gameState.HasSubscribers);
    }

    [Fact]
    public void AFailingActivityLogger_NeverReachesTheObservedModule()
    {
        var activity = new RecordingActivityLogger { Fail = true };
        var hunting = new FakeHuntingEngine();
        using var observer = new HuntingActivityObserver(activity, hunting, new FakeAutomationEngine(), new FakeGameStateProvider(), new ManualTimeProvider(), NullLogger<HuntingActivityObserver>.Instance);
        observer.Start();

        var publish = () => hunting.Publish(Snapshot(HuntingState.Searching, Stats(T0)), Move(HuntingState.Idle, HuntingState.Searching, T0));

        var exception = Record.Exception(publish);
        Assert.Null(exception);
    }
}

public sealed class HuntingStatisticsMonitorTests
{
    private readonly FakeHuntingEngine _hunting = new();
    private readonly RecordingActivityLogger _activity = new();
    private readonly ManualTimeProvider _time = new();

    private HuntingStatisticsMonitor Create(int history = 20)
    {
        var monitor = new HuntingStatisticsMonitor(_hunting, _activity, Settings(history: history), _time, NullLogger<HuntingStatisticsMonitor>.Instance);
        monitor.Start();
        return monitor;
    }

    private void StartSession(DateTimeOffset at) =>
        _hunting.Publish(Snapshot(HuntingState.Searching, Stats(at, activeSince: at)), Move(HuntingState.Idle, HuntingState.Searching, at));

    private void Activity(ActivityKind kind, double seconds, long? target = null) =>
        _activity.Record(new ActivityRecord(T0.AddSeconds(seconds), kind, ActivityLevel.Information, kind.ToString(), target, "Orc"));

    [Fact]
    public void BeforeAnySession_TheReportIsEmpty()
    {
        using var monitor = Create();

        Assert.Equal(HuntingStatisticsReport.Empty, monitor.Current);
        Assert.Empty(monitor.History);
    }

    [Fact]
    public void Counts_AndActiveTime_AreTheHuntingEnginesOwn_AndRatesDeriveFromThem()
    {
        using var monitor = Create();
        StartSession(T0);
        _hunting.Publish(Snapshot(HuntingState.Searching, Stats(T0, confirmed: 6, acquired: 12, probable: 2, lost: 1, active: TimeSpan.FromMinutes(30), abandoned: 3)));
        _time.Now = T0.AddHours(1);

        var report = monitor.Current;

        Assert.Equal((6, 2, 1, 3, 12), (report.ConfirmedKills, report.ProbableKills, report.TargetsLost, report.TargetsAbandoned, report.TargetsAcquired));
        Assert.Equal(8, report.EstimatedKills);
        Assert.Equal(TimeSpan.FromMinutes(30), report.ActiveTime);
        Assert.Equal(12, report.ConfirmedKillsPerHour);
        Assert.Equal(16, report.EstimatedKillsPerHour);
    }

    [Fact]
    public void TimeToKill_PausedTime_AndActivityCounts_AreDerived()
    {
        using var monitor = Create();
        StartSession(T0);

        Activity(ActivityKind.TargetAcquired, 0, 1);
        Activity(ActivityKind.ConfirmedKill, 10, 1);   // 10 s.
        Activity(ActivityKind.TargetAcquired, 12, 2);
        Activity(ActivityKind.ProbableKill, 32, 2);    // 20 s.
        Activity(ActivityKind.TargetAcquired, 40, 3);
        Activity(ActivityKind.TargetLost, 45, 3);      // Not a kill: no time to kill.
        Activity(ActivityKind.TargetAbandoned, 50, 4); // Counted by the engine, not here (see the counts test).
        Activity(ActivityKind.HealingUsed, 51);
        Activity(ActivityKind.HealingUsed, 52);
        Activity(ActivityKind.RestStarted, 53);
        Activity(ActivityKind.ErrorRecovered, 54);

        _hunting.Publish(_hunting.Current with { State = HuntingState.Paused }, Move(HuntingState.Attacking, HuntingState.Paused, T0.AddSeconds(60)));
        _hunting.Publish(_hunting.Current with { State = HuntingState.Attacking }, Move(HuntingState.Paused, HuntingState.Attacking, T0.AddSeconds(90)));
        _hunting.Publish(_hunting.Current with { State = HuntingState.Error, ErrorKind = HuntingErrorKind.GameUnavailable }, Move(HuntingState.Attacking, HuntingState.Error, T0.AddSeconds(95)));
        _time.Now = T0.AddSeconds(100);

        var report = monitor.Current;

        Assert.Equal(TimeSpan.FromSeconds(15), report.AverageTimeToKill);
        Assert.Equal(TimeSpan.FromSeconds(30), report.PausedTime);
        Assert.Equal((0, 2, 1, 1), (report.TargetsAbandoned, report.HealingUses, report.Rests, report.AutomaticRecoveries));
        Assert.Equal(1, report.ErrorsByKind[HuntingErrorKind.GameUnavailable]);
    }

    [Fact]
    public void AnOngoingPause_CountsUntilNow()
    {
        using var monitor = Create();
        StartSession(T0);
        _hunting.Publish(_hunting.Current with { State = HuntingState.Paused }, Move(HuntingState.Searching, HuntingState.Paused, T0.AddSeconds(10)));
        _time.Now = T0.AddSeconds(25);

        Assert.Equal(TimeSpan.FromSeconds(15), monitor.Current.PausedTime);
    }

    [Fact]
    public void Stop_EndsTheSession_IntoTheBoundedHistory_AndANewSessionStartsFresh()
    {
        using var monitor = Create(history: 2);
        var changed = 0;
        monitor.Changed += (_, _) => changed++;

        for (var session = 0; session < 3; session++)
        {
            var start = T0.AddMinutes(session * 10);
            StartSession(start);
            Activity(ActivityKind.HealingUsed, (session * 600) + 1);
            _hunting.Publish(Snapshot(HuntingState.Stopped, Stats(start, confirmed: session + 1, active: TimeSpan.FromMinutes(5))), Move(HuntingState.Searching, HuntingState.Stopped, start.AddMinutes(5)));
        }

        Assert.Equal(2, monitor.History.Count); // Bounded: the first session was dropped.
        Assert.Equal([2, 3], monitor.History.Select(h => h.ConfirmedKills));
        Assert.All(monitor.History, h => Assert.Equal(1, h.HealingUses));
        Assert.Equal(T0.AddMinutes(25), monitor.History[^1].EndedAt);
        Assert.True(changed > 0);

        StartSession(T0.AddHours(1));
        Assert.Equal((0, 0), (monitor.Current.ConfirmedKills, monitor.Current.HealingUses));
    }

    [Fact]
    public void ARecordArrivingJustAfterStop_StillCountsForTheSessionItHappenedIn()
    {
        using var monitor = Create();
        StartSession(T0);
        _hunting.Publish(Snapshot(HuntingState.Stopped, Stats(T0, active: TimeSpan.FromMinutes(1))), Move(HuntingState.Searching, HuntingState.Stopped, T0.AddSeconds(60)));
        Assert.Equal(0, Assert.Single(monitor.History).HealingUses);

        Activity(ActivityKind.HealingUsed, 59);  // Happened before the stop, delivered after it.
        Activity(ActivityKind.HealingUsed, 61);  // After the stop: not this session's.

        Assert.Equal(1, Assert.Single(monitor.History).HealingUses);
    }

    [Fact]
    public void ALateRecordFromThePreviousSession_DoesNotCountInTheNewOne()
    {
        using var monitor = Create();
        StartSession(T0.AddMinutes(10));

        Activity(ActivityKind.HealingUsed, 30); // T0 + 30 s: before this session started.

        Assert.Equal(0, monitor.Current.HealingUses);
    }

    [Fact]
    public void Stop_Unsubscribes()
    {
        var monitor = Create();
        monitor.Stop();

        Assert.False(_hunting.HasSubscribers);
    }
}

public sealed class MonitoringRegistrationTests
{
    private static ServiceProvider Build(params (string Key, string Value)[] values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IHuntingEngine>(new FakeHuntingEngine());
        services.AddSingleton<IAutomationEngine>(new FakeAutomationEngine());
        services.AddSingleton<IGameStateProvider>(new FakeGameStateProvider());
        services.AddSingleton<LineageClassicHunter.Abstractions.Application.IApplicationManager>(new FakeApplicationManager());
        services.AddSingleton<LineageClassicHunter.Abstractions.WindowsIntegration.IProcessMonitor>(new FakeProcessMonitor());
        services.AddSingleton<LineageClassicHunter.Abstractions.WindowsIntegration.IWindowTracker>(new FakeWindowTracker());
        services.AddSingleton<LineageClassicHunter.Abstractions.MemoryInspection.IMemoryInspector>(new FakeMemoryInspector());
        services.AddSingleton<LineageClassicHunter.Abstractions.Detection.IMonsterDetector>(new FakeDetector());
        services.AddSingleton<LineageClassicHunter.Abstractions.Tracking.IMonsterTracker>(new FakeTracker());
        services.AddSingleton<IErrorLog>(new NoErrors());
        services.AddSingleton<IPerformanceSource>(new FakeSource("Game State"));
        services.AddMonitoring(configuration);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    [Fact]
    public async Task AddMonitoring_RegistersTheModule_WhichObservesWhileRunning()
    {
        using var provider = Build();
        var module = Assert.Single(provider.GetServices<IApplicationModule>());
        Assert.Equal(("Logging & Monitoring", 100), (module.Name, module.Order));
        var hunting = (FakeHuntingEngine)provider.GetRequiredService<IHuntingEngine>();
        var activity = provider.GetRequiredService<IActivityLogger>();
        Assert.NotNull(provider.GetRequiredService<IHuntingStatisticsMonitor>());
        var performance = provider.GetRequiredService<IPerformanceMonitor>();
        Assert.NotNull(provider.GetRequiredService<IRuntimeStatusMonitor>());
        Assert.NotEmpty(provider.GetRequiredService<IDiagnosticsProvider>().Create().Sections);

        await module.InitializeAsync(TestContext.Current.CancellationToken);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (performance.Current.Metrics.Count == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The performance monitor did not take its first sample.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Contains(performance.Current.Metrics, m => m.Component == "Game State"); // Registered sources are collected.
        hunting.Publish(Snapshot(HuntingState.Searching, Stats(T0)), Move(HuntingState.Idle, HuntingState.Searching, T0));
        await module.ShutdownAsync(TestContext.Current.CancellationToken);
        hunting.Publish(Snapshot(HuntingState.Stopped, Stats(T0)), Move(HuntingState.Searching, HuntingState.Stopped, T0));

        Assert.Equal([ActivityKind.SessionStarted], activity.GetRecent().Select(r => r.Kind)); // Nothing after shutdown.
        Assert.False(hunting.HasSubscribers);
    }

    private sealed class NoErrors : IErrorLog
    {
        public ErrorLogSnapshot Current => ErrorLogSnapshot.Empty;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public void Clear()
        {
        }
    }

    [Theory]
    [InlineData("Monitoring:ActivityCapacity", "0")]
    [InlineData("Monitoring:SessionHistoryCapacity", "0")]
    [InlineData("Monitoring:SampleIntervalSeconds", "0")]
    [InlineData("Monitoring:OverrunWarningSamples", "0")]
    public void InvalidSettings_FailOnResolve(string key, string value)
    {
        using var provider = Build((key, value));

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<MonitoringSettings>>().Value);
    }
}
