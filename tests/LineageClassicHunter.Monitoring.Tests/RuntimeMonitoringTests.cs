using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static LineageClassicHunter.Monitoring.Tests.T;

namespace LineageClassicHunter.Monitoring.Tests;

public sealed class HealthRulesTests
{
    [Theory]
    [InlineData(DetectionStatus.Ok, HealthLevel.Good)]
    [InlineData(DetectionStatus.CaptureFailed, HealthLevel.Error)]
    [InlineData(DetectionStatus.Error, HealthLevel.Error)]
    [InlineData(DetectionStatus.NoWindow, HealthLevel.Inactive)]
    [InlineData(DetectionStatus.Disabled, HealthLevel.Inactive)]
    [InlineData(DetectionStatus.NotConfigured, HealthLevel.Inactive)]
    public void Detection_IsSupplementary_SoOnlyFailuresAreErrors(DetectionStatus status, HealthLevel expected) =>
        Assert.Equal(expected, HealthRules.Of(DetectionSnapshot.Initial with { Status = status }));

    [Fact]
    public void Worst_PicksTheMostSevere_AndOverallIncludesTheApplication()
    {
        Assert.Equal(HealthLevel.Inactive, HealthRules.Worst([]));
        Assert.Equal(HealthLevel.Error, HealthRules.Worst([HealthLevel.Good, HealthLevel.Error, HealthLevel.Warning]));

        var status = new RuntimeStatus(T0, ApplicationState.Faulted, [new ModuleHealth("A", HealthLevel.Good, "", T0)]);
        Assert.Equal(HealthLevel.Error, status.Overall);
    }

    [Fact]
    public void AReadyGameState_WithAVerificationMismatch_NeedsAttention()
    {
        var mismatch = new VisualVerification(new FactVerification(VerificationStatus.Mismatch, "memory 95% vs screen 30%"), FactVerification.NotPossible, FactVerification.NotPossible);
        var ready = GameState.Initial with { Sequence = 1, Status = GameStateStatus.Ready };

        Assert.Equal(HealthLevel.Good, HealthRules.Of(ready));
        Assert.Equal(HealthLevel.Warning, HealthRules.Of(ready with { Verification = mismatch }));
    }

    [Fact]
    public void Rules_RejectNull() =>
        Assert.Throws<ArgumentNullException>(() => HealthRules.Of((GameProcessSnapshot)null!));
}

public sealed class PerformanceMonitorTests
{
    private readonly SteppingClock _clock = new();
    private readonly FakeProbe _probe = new();

    private PerformanceMonitor Create(int warningSamples = 3, params IPerformanceSource[] sources) =>
        new(sources, _probe, Options.Create(new Configuration.MonitoringSettings { OverrunWarningSamples = warningSamples }), _clock, NullLogger<PerformanceMonitor>.Instance);

    [Fact]
    public void Sample_CollectsEverySource_AndTheProcessResources()
    {
        using var monitor = Create(sources: [new FakeSource("Game State"), new FakeSource("Detection")]);
        var changed = 0;
        monitor.Changed += (_, _) => changed++;

        var snapshot = monitor.SampleNow();

        Assert.Equal(["Game State", "Detection"], snapshot.Metrics.Select(m => m.Component).Distinct());
        Assert.Equal(100, snapshot.Process!.WorkingSetMegabytes);
        Assert.Equal(80, snapshot.Process.PrivateMegabytes);
        Assert.Equal((20, 300), (snapshot.Process.Threads, snapshot.Process.Handles));
        Assert.Empty(snapshot.Warnings);
        Assert.Same(snapshot, monitor.Current);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void Cpu_IsTheProcessorTimeShareSinceThePreviousSample()
    {
        using var monitor = Create();
        Assert.Equal(0, monitor.SampleNow().Process!.CpuPercent); // No previous sample.

        _clock.Advance(TimeSpan.FromSeconds(1));
        _probe.Counters = _probe.Counters with { TotalProcessorTime = TimeSpan.FromMilliseconds(Environment.ProcessorCount * 250) };

        Assert.Equal(25, monitor.SampleNow().Process!.CpuPercent, 1);
    }

    [Fact]
    public void AFailingSource_OrProbe_IsReportedAsAWarning_NotThrown()
    {
        using var monitor = Create(sources: [new FakeSource("Broken") { Fail = true }, new FakeSource("Fine")]);
        _probe.Throw = new InvalidOperationException("no access");

        var snapshot = monitor.SampleNow();

        Assert.Contains(snapshot.Warnings, w => w.StartsWith("Broken: metrics unavailable", StringComparison.Ordinal));
        Assert.Contains(snapshot.Warnings, w => w.StartsWith("Process resources unavailable", StringComparison.Ordinal));
        Assert.Null(snapshot.Process);
        Assert.All(snapshot.Metrics, m => Assert.Equal("Fine", m.Component));
    }

    [Fact]
    public void PersistentOverruns_ProduceAWarning_ThatClearsWhenTheyStop()
    {
        var source = new FakeSource("Detection");
        using var monitor = Create(warningSamples: 2, source);

        monitor.SampleNow(); // Baseline.
        source.Overruns = 1;
        Assert.Empty(monitor.SampleNow().Warnings); // One growing sample is not persistent.
        source.Overruns = 2;
        var warned = monitor.SampleNow();
        Assert.Contains(warned.Warnings, w => w.StartsWith("Detection: its work took longer than its interval in 2 consecutive samples", StringComparison.Ordinal));

        Assert.Empty(monitor.SampleNow().Warnings); // No new overrun: cleared.
    }
}

public sealed class RuntimeStatusMonitorTests
{
    private readonly FakeApplicationManager _application = new();
    private readonly FakeProcessMonitor _process = new();
    private readonly FakeWindowTracker _window = new();
    private readonly FakeMemoryInspector _memory = new();
    private readonly FakeGameStateProvider _gameState = new();
    private readonly FakeDetector _detector = new();
    private readonly FakeTracker _tracker = new();
    private readonly FakeHuntingEngine _hunting = new();
    private readonly FakeAutomationEngine _automation = new();
    private readonly SteppingClock _clock = new();

    private RuntimeStatusMonitor Create()
    {
        var monitor = new RuntimeStatusMonitor(new Lazy<LineageClassicHunter.Abstractions.Application.IApplicationManager>(_application), _process, _window, _memory, _gameState, _detector, _tracker, _hunting, _automation, _clock, NullLogger<RuntimeStatusMonitor>.Instance);
        monitor.Start();
        return monitor;
    }

    private ModuleHealth Module(RuntimeStatusMonitor monitor, string name) => monitor.Current.Modules.Single(m => m.Module == name);

    [Fact]
    public void ListsEveryModule_InPipelineOrder_WithTheSharedHealthRules()
    {
        using var monitor = Create();

        Assert.Equal(
            ["Game process", "Game window", "Memory Inspection", "Game State", "Detection", "Monster Tracking", "Hunting Engine", "Automation"],
            monitor.Current.Modules.Select(m => m.Module));
        Assert.All(monitor.Current.Modules, m => Assert.Equal(HealthLevel.Inactive, m.Health));
    }

    [Fact]
    public void FollowsModuleChanges_KeepsSinceWhileTheLevelIsUnchanged_AndReportsChangesOnce()
    {
        using var monitor = Create();
        var changed = 0;
        monitor.Changed += (_, _) => changed++;

        _clock.Advance(TimeSpan.FromSeconds(1));
        _process.Publish(new GameProcessSnapshot(GameProcessStatus.SelectionRequired, null, [], "Choose."));
        var selection = Module(monitor, "Game process");
        Assert.Equal((HealthLevel.Warning, "0 instances: selection required"), (selection.Health, selection.Summary));
        Assert.Equal(_clock.GetUtcNow(), selection.Since);

        _clock.Advance(TimeSpan.FromSeconds(1));
        _hunting.Publish(Snapshot(HuntingState.Error, Stats(T0), error: HuntingErrorKind.GameUnavailable));
        Assert.Equal((HealthLevel.Error, "Error (GameUnavailable)"), (Module(monitor, "Hunting Engine").Health, Module(monitor, "Hunting Engine").Summary));
        Assert.Equal(T0.AddSeconds(1), Module(monitor, "Game process").Since); // Unchanged module keeps its time.
        Assert.Equal(HealthLevel.Error, monitor.Current.Overall);

        var before = changed;
        _window.Raise(); // Nothing changed.
        Assert.Equal(before, changed);
    }

    [Fact]
    public void Stop_Unsubscribes()
    {
        var monitor = Create();
        monitor.Stop();

        Assert.False(_application.HasSubscribers || _process.HasSubscribers || _window.HasSubscribers || _hunting.HasSubscribers);
    }
}

public sealed class DiagnosticsProviderTests
{
    private static DiagnosticsProvider Create(
        IConfiguration? configuration = null,
        FakeAutomationEngine? automation = null,
        FakeProcessMonitor? process = null,
        RecordingActivityLogger? activity = null)
    {
        var hunting = new FakeHuntingEngine();
        var gameState = new FakeGameStateProvider();
        var window = new FakeWindowTracker();
        var memory = new FakeMemoryInspector();
        automation ??= new FakeAutomationEngine();
        process ??= new FakeProcessMonitor();
        var runtime = new RuntimeStatusMonitor(new Lazy<LineageClassicHunter.Abstractions.Application.IApplicationManager>(new FakeApplicationManager()), process, window, memory, gameState, new FakeDetector(), new FakeTracker(), hunting, automation, TimeProvider.System, NullLogger<RuntimeStatusMonitor>.Instance);
        var performance = new PerformanceMonitor([new FakeSource("Game State")], new FakeProbe(), Options.Create(new Configuration.MonitoringSettings()), TimeProvider.System, NullLogger<PerformanceMonitor>.Instance);
        performance.SampleNow();
        var statistics = new HuntingStatisticsMonitor(hunting, activity ?? new RecordingActivityLogger(), Settings(), TimeProvider.System, NullLogger<HuntingStatisticsMonitor>.Instance);
        return new DiagnosticsProvider(
            configuration ?? new ConfigurationBuilder().Build(), runtime, performance, new EmptyErrorLog(), statistics, activity ?? new RecordingActivityLogger(),
            process, window, memory, gameState, hunting, automation, TimeProvider.System);
    }

    [Fact]
    public void Report_HasEverySection_AndRendersAsText()
    {
        var report = Create().Create();

        Assert.Equal(
            ["Application", "Environment", "Game connection", "Configuration", "Module health", "Performance", "Errors", "Hunting statistics", "Recent activity"],
            report.Sections.Select(s => s.Title));
        var text = report.ToText();
        Assert.StartsWith("Lineage Classic Hunter diagnostic report", text, StringComparison.Ordinal);
        Assert.Contains("== Module health ==", text, StringComparison.Ordinal);
        Assert.Contains("Game State", text, StringComparison.Ordinal); // A performance source.
        Assert.DoesNotContain(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Configuration_IsSummarised_WithoutAnyMemoryLayoutDetails()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WindowsIntegration:GameProcessNames:0"] = "lineage",
            ["MemoryInspection:Fields:0:Name"] = "Player.Hp",
            ["MemoryInspection:Fields:0:Path"] = "Game.exe+1A2B3C, 10",
            ["Automation:Keys:Heal"] = "F5",
        }).Build();

        var text = Create(configuration).Create().ToText();

        Assert.Contains("lineage", text, StringComparison.Ordinal);
        Assert.Contains("1 field(s)", text, StringComparison.Ordinal);
        Assert.Contains("heal key: F5", text, StringComparison.Ordinal);
        Assert.DoesNotContain("1A2B3C", text, StringComparison.Ordinal); // Counts only, never offsets.
    }

    [Fact]
    public void Hints_ExplainCommonProblems()
    {
        var automation = new FakeAutomationEngine();
        automation.Publish(AutomationSnapshot.Initial with { Status = AutomationStatus.Faulted, Detail = "denied" });
        var process = new FakeProcessMonitor();
        process.Publish(new GameProcessSnapshot(GameProcessStatus.NotConfigured, null, [], "No name."));

        var hints = Create(automation: automation, process: process).Create().Sections.Single(s => s.Title == "Hints");

        Assert.Contains(hints.Entries, e => e.Key == "No game configured");
        if (!Environment.IsPrivilegedProcess)
        {
            Assert.Contains(hints.Entries, e => e.Key == "Input blocked" && e.Value.Contains("UIPI", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void PathsUnderTheUserProfile_AreShortened()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.Equal(@"%LOCALAPPDATA%\Games\lineage.exe", DiagnosticsProvider.ShortenPath(local + @"\Games\lineage.exe"));
        Assert.Equal(@"%USERPROFILE%\Desktop\lineage.exe", DiagnosticsProvider.ShortenPath(profile + @"\Desktop\lineage.exe"));
        Assert.Equal(@"D:\Games\lineage.exe", DiagnosticsProvider.ShortenPath(@"D:\Games\lineage.exe"));
        Assert.Equal("-", DiagnosticsProvider.ShortenPath(null));
    }

    [Fact]
    public void RecentActivity_IsIncluded_UpToTheLimit()
    {
        var activity = new RecordingActivityLogger();
        for (var i = 0; i < 15; i++)
        {
            activity.Record(new ActivityRecord(T0.AddSeconds(i), ActivityKind.HealingUsed, ActivityLevel.Information, $"heal {i}"));
        }

        var section = Create(activity: activity).Create().Sections.Single(s => s.Title == "Recent activity");

        Assert.Equal(DiagnosticsProvider.RecentActivity, section.Entries.Count);
        Assert.EndsWith("heal 14", section.Entries[^1].Value, StringComparison.Ordinal);
    }

    private sealed class EmptyErrorLog : IErrorLog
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
}
