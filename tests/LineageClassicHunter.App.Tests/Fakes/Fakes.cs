using LineageClassicHunter.App.Diagnostics;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Theming;
using LineageClassicHunter.App.Threading;

namespace LineageClassicHunter.App.Tests.Fakes;

/// <summary>Runs posted actions immediately on the calling thread.</summary>
internal sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public int PostCount { get; private set; }

    public void Post(Action action)
    {
        PostCount++;
        action();
    }
}

/// <summary>Captures posted actions so a test controls when they run.</summary>
internal sealed class QueuedUiDispatcher : IUiDispatcher
{
    private readonly Queue<Action> _queue = new();

    public void Post(Action action) => _queue.Enqueue(action);

    public void RunAll()
    {
        while (_queue.TryDequeue(out var action))
        {
            action();
        }
    }
}

internal sealed class FakeApplicationManager : IApplicationManager
{
    public ApplicationState State { get; private set; } = ApplicationState.Created;

    public Exception? LastError => null;

    public event EventHandler<ApplicationStateChangedEventArgs>? StateChanged;

    public bool HasSubscribers => StateChanged is not null;

    public void Transition(ApplicationState next)
    {
        var previous = State;
        State = next;
        StateChanged?.Invoke(this, new ApplicationStateChangedEventArgs(previous, next));
    }

    public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal sealed class FakeProcessMonitor : IProcessMonitor
{
    public GameProcessSnapshot Current { get; private set; } = GameProcessSnapshot.Initial;

    public event EventHandler<GameProcessChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(GameProcessSnapshot next)
    {
        var previous = Current;
        Current = next;
        Changed?.Invoke(this, new GameProcessChangedEventArgs(previous, next));
    }

    public GameProcessSnapshot Refresh() => Current;

    /// <summary>Process IDs passed to <see cref="SelectProcess"/>, in order.</summary>
    public List<int> Selected { get; } = [];

    public int ClearCount { get; private set; }

    /// <summary>
    /// Like the real monitor: selecting a current candidate succeeds and publishes it as Running; anything else fails.
    /// </summary>
    public bool SelectProcess(int processId)
    {
        Selected.Add(processId);
        var match = Current.Candidates.FirstOrDefault(c => c.ProcessId == processId);
        if (match is null)
        {
            return false;
        }

        Publish(new GameProcessSnapshot(GameProcessStatus.Running, match, Current.Candidates, null));
        return true;
    }

    public void ClearSelection()
    {
        ClearCount++;
        Publish(Current.Candidates.Count > 1
            ? new GameProcessSnapshot(GameProcessStatus.SelectionRequired, null, Current.Candidates, "Choose one.")
            : Current);
    }
}

internal sealed class FakeWindowTracker : IWindowTracker
{
    public GameWindowSnapshot Current { get; private set; } = GameWindowSnapshot.Initial;

    public event EventHandler<GameWindowChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(GameWindowSnapshot next)
    {
        var previous = Current;
        Current = next;
        Changed?.Invoke(this, new GameWindowChangedEventArgs(previous, next));
    }

    public GameWindowSnapshot Refresh() => Current;
}

internal sealed class FakeMemoryInspector : IMemoryInspector
{
    public MemoryInspectionSnapshot Current { get; private set; } = MemoryInspectionSnapshot.Initial;

    public event EventHandler<MemoryInspectionChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(MemoryInspectionSnapshot next)
    {
        var previous = Current;
        Current = next;
        Changed?.Invoke(this, new MemoryInspectionChangedEventArgs(previous, next));
    }

    public MemoryInspectionSnapshot Refresh() => Current;
}

internal sealed class FakeGameStateProvider : IGameStateProvider
{
    public GameState Current { get; private set; } = GameState.Initial;

    public event EventHandler<GameStateChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    /// <summary>Publishes <paramref name="next"/>; like the real service, the sequence always increases.</summary>
    public void Publish(GameState next)
    {
        var previous = Current;
        next = next.Sequence > previous.Sequence ? next : next with { Sequence = previous.Sequence + 1 };
        Current = next;
        Changed?.Invoke(this, new GameStateChangedEventArgs(previous, next));
    }

    public GameState Refresh() => Current;
}

internal sealed class FakeMonsterDetector : IMonsterDetector
{
    public DetectionSnapshot Current { get; private set; } = DetectionSnapshot.Initial;

    public event EventHandler<DetectionChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(DetectionSnapshot next)
    {
        var previous = Current;
        Current = next;
        Changed?.Invoke(this, new DetectionChangedEventArgs(previous, next));
    }

    public DetectionSnapshot Detect() => Current;
}

internal sealed class FakeMonsterTracker : IMonsterTracker
{
    public TrackingSnapshot Current { get; private set; } = TrackingSnapshot.Initial;

    public event EventHandler<TrackingChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    /// <summary>Publishes <paramref name="next"/>; like the real service, the sequence always increases.</summary>
    public void Publish(TrackingSnapshot next)
    {
        var previous = Current;
        next = next.Sequence > previous.Sequence ? next : next with { Sequence = previous.Sequence + 1 };
        Current = next;
        Changed?.Invoke(this, new TrackingChangedEventArgs(previous, next));
    }

    public TrackingSnapshot Update() => Current;
}

internal sealed class FakeDecisionAdvisor : IDecisionAdvisor
{
    public DecisionSnapshot Current { get; private set; } = DecisionSnapshot.Initial;

    public event EventHandler<DecisionChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    /// <summary>Publishes <paramref name="next"/>; like the real service, the sequence always increases.</summary>
    public void Publish(DecisionSnapshot next)
    {
        var previous = Current;
        next = next.Sequence > previous.Sequence ? next : next with { Sequence = previous.Sequence + 1 };
        Current = next;
        Changed?.Invoke(this, new DecisionChangedEventArgs(previous, next));
    }

    public DecisionSnapshot Evaluate() => Current;
}

internal sealed class FakeHuntingEngine : IHuntingEngine
{
    public HuntingSnapshot Current { get; private set; } = HuntingSnapshot.Initial;

    public event EventHandler<HuntingChangedEventArgs>? Changed;

    public event EventHandler<HuntingCommandEventArgs>? CommandIssued
    {
        add { }
        remove { }
    }

    public bool HasSubscribers => Changed is not null;

    /// <summary>Publishes <paramref name="next"/>; like the real service, the sequence always increases.</summary>
    public void Publish(HuntingSnapshot next)
    {
        var previous = Current;
        next = next.Sequence > previous.Sequence ? next : next with { Sequence = previous.Sequence + 1 };
        Current = next;
        Changed?.Invoke(this, new HuntingChangedEventArgs(previous, next, []));
    }

    /// <summary>Raises a change event exactly as given (e.g. a late, older event), without changing <see cref="Current"/>.</summary>
    public void Deliver(HuntingSnapshot snapshot) => Changed?.Invoke(this, new HuntingChangedEventArgs(snapshot, snapshot, []));

    public HuntingCommandResult Start() => HuntingCommandResult.Rejected("fake");

    public HuntingCommandResult Pause() => HuntingCommandResult.Rejected("fake");

    public HuntingCommandResult Resume() => HuntingCommandResult.Rejected("fake");

    public Task<HuntingCommandResult> StopAsync(CancellationToken cancellationToken = default) => Task.FromResult(HuntingCommandResult.Rejected("fake"));
}

internal sealed class FakeSessionController : IHuntingSessionController
{
    public List<string> Calls { get; } = [];

    public HuntingCommandResult NextResult { get; set; } = HuntingCommandResult.Ok("ok");

    public HuntingCommandResult Start() => Record("Start");

    public HuntingCommandResult Pause() => Record("Pause");

    public HuntingCommandResult Resume() => Record("Resume");

    public Task<HuntingCommandResult> StopAsync(CancellationToken cancellationToken = default) => Task.FromResult(Record("Stop"));

    private HuntingCommandResult Record(string call)
    {
        Calls.Add(call);
        return NextResult;
    }
}

internal sealed class FakeAutomationEngine : IAutomationEngine
{
    public AutomationSnapshot Current { get; private set; } = AutomationSnapshot.Initial;

    public event EventHandler<AutomationChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    /// <summary>Publishes <paramref name="next"/>; like the real service, the sequence always increases.</summary>
    public void Publish(AutomationSnapshot next)
    {
        var previous = Current;
        next = next.Sequence > previous.Sequence ? next : next with { Sequence = previous.Sequence + 1 };
        Current = next;
        Changed?.Invoke(this, new AutomationChangedEventArgs(previous, next));
    }
}

internal sealed class FakeThemeService : IThemeService
{
    public AppTheme Theme { get; private set; } = AppTheme.Light;

    public bool IsDark => Theme == AppTheme.Dark;

    public List<AppTheme> Applied { get; } = [];

    public event EventHandler? Changed;

    public bool HasSubscribers => Changed is not null;

    public void SetTheme(AppTheme theme)
    {
        Theme = theme;
        Applied.Add(theme);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FakeSettingsDialog : ISettingsDialog
{
    public bool Result { get; set; }

    public int Shown { get; private set; }

    public bool ShowDialog()
    {
        Shown++;
        return Result;
    }
}

internal sealed class FakeWindowCandidates : IWindowCandidateProvider
{
    public List<WindowCandidate> Candidates { get; } = [];

    public int Calls { get; private set; }

    /// <summary>When set, <see cref="GetCandidates"/> throws it (window enumeration failed).</summary>
    public Exception? Throw { get; set; }

    public IReadOnlyList<WindowCandidate> GetCandidates()
    {
        Calls++;
        return Throw is null ? [.. Candidates] : throw Throw;
    }
}

/// <summary>Records <see cref="ISettingsService.SetValue"/> calls; optionally fails them.</summary>
internal sealed class FakeSettingsService : ISettingsService
{
    public Dictionary<string, string> Values { get; } = [];

    public Exception? ThrowOnSet { get; set; }

    public string UserSettingsPath => "fake.json";

    public Microsoft.Extensions.Configuration.IConfiguration LoadDefaults() => throw new NotSupportedException();

    public Microsoft.Extensions.Configuration.IConfiguration LoadEffective() => throw new NotSupportedException();

    public IReadOnlyList<string> Save(
        IReadOnlyDictionary<string, string?> scalars,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> collections) => throw new NotSupportedException();

    public void SetValue(string key, string value)
    {
        if (ThrowOnSet is not null)
        {
            throw ThrowOnSet;
        }

        Values[key] = value;
    }
}

/// <summary>Clock that only moves when told to, and never fires timers.</summary>
internal sealed class FrozenTimeProvider : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new NeverTimer();

    private sealed class NeverTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class FakeActivityFeed(int capacity) : IActivityFeed
{
    private readonly List<ActivityEntry> _entries = [];

    public int Capacity { get; } = capacity;

    public event EventHandler<ActivityEntry>? EntryAdded;

    public bool HasSubscribers => EntryAdded is not null;

    public IReadOnlyList<ActivityEntry> GetRecent() => [.. _entries];

    /// <summary>Stores the entry without raising <see cref="EntryAdded"/> (pre-existing history).</summary>
    public ActivityEntry Seed(string message)
    {
        var entry = Create(message);
        _entries.Add(entry);
        return entry;
    }

    public ActivityEntry Publish(string message)
    {
        var entry = Create(message);
        _entries.Add(entry);
        EntryAdded?.Invoke(this, entry);
        return entry;
    }

    public void Raise(ActivityEntry entry) => EntryAdded?.Invoke(this, entry);

    private static ActivityEntry Create(string message) =>
        new(DateTimeOffset.Now, ActivityLevel.Information, "Test", message);
}

internal sealed class FakeDiagnosticsDialog : IDiagnosticsDialog
{
    public int Shown { get; private set; }

    public void Show() => Shown++;
}

internal sealed class FakeCalibrationDialog : ICalibrationDialog
{
    public int Shown { get; private set; }

    /// <summary>The callback of the last <see cref="Show"/>; invoke it to simulate a save in the window.</summary>
    public Action? OnSaved { get; private set; }

    public void Show(Action onSaved)
    {
        Shown++;
        OnSaved = onSaved;
    }
}

/// <summary>Scripted <see cref="IScreenCalibration"/>: returns <see cref="Next"/> and records what was saved.</summary>
internal sealed class FakeScreenCalibration : IScreenCalibration
{
    public CalibrationCapture Next { get; set; } = CalibrationCapture.Failed("No game window.");

    public BarColourRange? Colour { get; set; } = new(170, 10, 120, 255, 120, 255, 0.95);

    public List<(ScreenRectangle Region, string Path)> SavedRegions { get; } = [];

    public int Captures { get; private set; }

    public CalibrationCapture CaptureGameWindow()
    {
        Captures++;
        return Next;
    }

    public BarColourRange? EstimateBarColour(CapturedFrame frame, ScreenRectangle region) => Colour;

    public void SaveRegion(CapturedFrame frame, ScreenRectangle region, string path) => SavedRegions.Add((region, path));
}

internal sealed class FakeStatisticsMonitor : IHuntingStatisticsMonitor
{
    public HuntingStatisticsReport Current { get; set; } = HuntingStatisticsReport.Empty;

    public List<HuntingStatisticsReport> Sessions { get; } = [];

    public IReadOnlyList<HuntingStatisticsReport> History => Sessions;

    public event EventHandler? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(HuntingStatisticsReport report)
    {
        Current = report;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FakeRuntimeStatus : IRuntimeStatusMonitor
{
    public RuntimeStatus Current { get; private set; } = RuntimeStatus.Initial;

    public event EventHandler? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(RuntimeStatus status)
    {
        Current = status;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FakePerformanceMonitor : IPerformanceMonitor
{
    public PerformanceSnapshot Current { get; private set; } = PerformanceSnapshot.Initial;

    public int Samples { get; private set; }

    public event EventHandler? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(PerformanceSnapshot snapshot)
    {
        Current = snapshot;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public PerformanceSnapshot SampleNow()
    {
        Samples++;
        Changed?.Invoke(this, EventArgs.Empty);
        return Current;
    }
}

internal sealed class FakeErrorLog : IErrorLog
{
    public ErrorLogSnapshot Current { get; private set; } = ErrorLogSnapshot.Empty;

    public event EventHandler? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(ErrorLogSnapshot snapshot)
    {
        Current = snapshot;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear() => Publish(ErrorLogSnapshot.Empty);
}

internal sealed class FakeDiagnostics : IDiagnosticsProvider
{
    public int Created { get; private set; }

    public DiagnosticReport Create()
    {
        Created++;
        return new DiagnosticReport(DateTimeOffset.UnixEpoch, [new DiagnosticSection("Test", [new DiagnosticEntry("Key", "Value")])]);
    }
}

internal sealed class FakeReportExport : IReportExport
{
    public bool ClipboardAvailable { get; set; } = true;

    public string? Copied { get; private set; }

    /// <summary>Path returned by <see cref="SaveAs"/> (null = the user cancelled).</summary>
    public string? SavePath { get; set; } = @"C:\Reports\report.txt";

    public Exception? SaveFailure { get; set; }

    public (string FileName, string Text)? Saved { get; private set; }

    public bool CopyToClipboard(string text)
    {
        if (!ClipboardAvailable)
        {
            return false;
        }

        Copied = text;
        return true;
    }

    public string? SaveAs(string suggestedFileName, string text)
    {
        if (SaveFailure is not null)
        {
            throw SaveFailure;
        }

        if (SavePath is not null)
        {
            Saved = (suggestedFileName, text);
        }

        return SavePath;
    }
}
