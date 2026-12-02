using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Monitoring.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using GameStateModel = LineageClassicHunter.Abstractions.GameState.GameState;

namespace LineageClassicHunter.Monitoring.Tests;

internal static class T
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    public static IOptions<MonitoringSettings> Settings(int activity = 500, int history = 20) =>
        Options.Create(new MonitoringSettings { ActivityCapacity = activity, SessionHistoryCapacity = history });

    public static TrackedMonster Monster(long id, string name = "Orc", double? hp = 1.0) =>
        new(id, id + 100, name, new WorldPosition(1, 0), WorldVelocity.Zero, hp, true, TrackSources.GameState, T0, T0, 0, 1);

    public static HuntingStatistics Stats(DateTimeOffset? started, int confirmed = 0, int acquired = 0, int probable = 0, int lost = 0, TimeSpan? active = null, DateTimeOffset? activeSince = null, int abandoned = 0) =>
        new(started, confirmed, acquired, active ?? TimeSpan.Zero, activeSince, probable, lost, abandoned);

    public static HuntingSnapshot Snapshot(HuntingState state, HuntingStatistics statistics, TrackedMonster? target = null, string reason = "", HuntingErrorKind error = HuntingErrorKind.None) =>
        HuntingSnapshot.Initial with { Sequence = 1, State = state, Statistics = statistics, Target = target, Reason = reason, ErrorKind = error };

    public static HuntingTransition Move(HuntingState from, HuntingState to, DateTimeOffset at, string reason = "") => new(from, to, reason, at);
}

internal sealed class ManualTimeProvider : TimeProvider
{
    public DateTimeOffset Now { get; set; } = T.T0;

    public override DateTimeOffset GetUtcNow() => Now;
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

    public void Publish(HuntingSnapshot next, params HuntingTransition[] transitions)
    {
        var previous = Current;
        Current = next;
        Changed?.Invoke(this, new HuntingChangedEventArgs(previous, next, transitions));
    }

    public HuntingCommandResult Start() => HuntingCommandResult.Rejected("fake");

    public HuntingCommandResult Pause() => HuntingCommandResult.Rejected("fake");

    public HuntingCommandResult Resume() => HuntingCommandResult.Rejected("fake");

    public Task<HuntingCommandResult> StopAsync(CancellationToken cancellationToken = default) => Task.FromResult(HuntingCommandResult.Rejected("fake"));
}

internal sealed class FakeAutomationEngine : IAutomationEngine
{
    public AutomationSnapshot Current { get; private set; } = AutomationSnapshot.Initial;

    public bool IsEnabled => true;

    public event EventHandler<AutomationChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(AutomationSnapshot next)
    {
        var previous = Current;
        Current = next;
        Changed?.Invoke(this, new AutomationChangedEventArgs(previous, next));
    }

    public static HuntingCommand Command(DecisionAction action) => new(HuntingCommandKind.Execute, action, null, "test", T.T0);
}

internal sealed class FakeGameStateProvider : IGameStateProvider
{
    public GameStateModel Current { get; private set; } = GameStateModel.Initial;

    public event EventHandler<GameStateChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(GameStateStatus status)
    {
        var previous = Current;
        Current = previous with { Sequence = previous.Sequence + 1, Status = status };
        Changed?.Invoke(this, new GameStateChangedEventArgs(previous, Current));
    }

    public GameStateModel Refresh() => Current;
}

/// <summary>Records the activity, or fails on demand.</summary>
internal sealed class RecordingActivityLogger : IActivityLogger
{
    public List<ActivityRecord> Records { get; } = [];

    public bool Fail { get; set; }

    public int Capacity => 1000;

    public event EventHandler<ActivityRecord>? Recorded;

    public void Record(ActivityRecord record)
    {
        if (Fail)
        {
            throw new InvalidOperationException("logger failed");
        }

        Records.Add(record);
        Recorded?.Invoke(this, record);
    }

    public IReadOnlyList<ActivityRecord> GetRecent() => [.. Records];
}

/// <summary>Captures log entries with their scope properties.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public List<(string Category, LogLevel Level, string Message, IReadOnlyDictionary<string, object?> Scope)> Entries { get; } = [];

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(CapturingLoggerProvider owner, string category) : ILogger
    {
        private IReadOnlyDictionary<string, object?> _scope = new Dictionary<string, object?>();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                _scope = pairs.ToDictionary(p => p.Key, p => p.Value);
            }

            return new Reset(this);
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.Entries.Add((category, logLevel, formatter(state, exception), _scope));

        private sealed class Reset(CapturingLogger logger) : IDisposable
        {
            public void Dispose() => logger._scope = new Dictionary<string, object?>();
        }
    }
}

internal sealed class FakeApplicationManager : LineageClassicHunter.Abstractions.Application.IApplicationManager
{
    public LineageClassicHunter.Abstractions.Application.ApplicationState State { get; private set; } = LineageClassicHunter.Abstractions.Application.ApplicationState.Created;

    public Exception? LastError => null;

    public event EventHandler<LineageClassicHunter.Abstractions.Application.ApplicationStateChangedEventArgs>? StateChanged;

    public bool HasSubscribers => StateChanged is not null;

    public void Move(LineageClassicHunter.Abstractions.Application.ApplicationState next)
    {
        var previous = State;
        State = next;
        StateChanged?.Invoke(this, new(previous, next, null));
    }

    public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal sealed class FakeProcessMonitor : LineageClassicHunter.Abstractions.WindowsIntegration.IProcessMonitor
{
    public LineageClassicHunter.Abstractions.WindowsIntegration.GameProcessSnapshot Current { get; private set; } = LineageClassicHunter.Abstractions.WindowsIntegration.GameProcessSnapshot.Initial;

    public event EventHandler<LineageClassicHunter.Abstractions.WindowsIntegration.GameProcessChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(LineageClassicHunter.Abstractions.WindowsIntegration.GameProcessSnapshot next)
    {
        var previous = Current;
        Current = next;
        Changed?.Invoke(this, new(previous, next));
    }

    public LineageClassicHunter.Abstractions.WindowsIntegration.GameProcessSnapshot Refresh() => Current;

    public bool SelectProcess(int processId) => false;

    public void ClearSelection()
    {
    }
}

internal sealed class FakeWindowTracker : LineageClassicHunter.Abstractions.WindowsIntegration.IWindowTracker
{
    public LineageClassicHunter.Abstractions.WindowsIntegration.GameWindowSnapshot Current { get; set; } = LineageClassicHunter.Abstractions.WindowsIntegration.GameWindowSnapshot.Initial;

    public event EventHandler<LineageClassicHunter.Abstractions.WindowsIntegration.GameWindowChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public LineageClassicHunter.Abstractions.WindowsIntegration.GameWindowSnapshot Refresh() => Current;

    public void Raise() => Changed?.Invoke(this, new(Current, Current));
}

internal sealed class FakeMemoryInspector : LineageClassicHunter.Abstractions.MemoryInspection.IMemoryInspector
{
    public LineageClassicHunter.Abstractions.MemoryInspection.MemoryInspectionSnapshot Current { get; private set; } = LineageClassicHunter.Abstractions.MemoryInspection.MemoryInspectionSnapshot.Initial;

    public event EventHandler<LineageClassicHunter.Abstractions.MemoryInspection.MemoryInspectionChangedEventArgs>? Changed;

    public void Publish(LineageClassicHunter.Abstractions.MemoryInspection.MemoryInspectionSnapshot next)
    {
        var previous = Current;
        Current = next;
        Changed?.Invoke(this, new(previous, next));
    }

    public LineageClassicHunter.Abstractions.MemoryInspection.MemoryInspectionSnapshot Refresh() => Current;
}

internal sealed class FakeDetector : LineageClassicHunter.Abstractions.Detection.IMonsterDetector
{
    public LineageClassicHunter.Abstractions.Detection.DetectionSnapshot Current { get; set; } = LineageClassicHunter.Abstractions.Detection.DetectionSnapshot.Initial;

    public event EventHandler<LineageClassicHunter.Abstractions.Detection.DetectionChangedEventArgs>? Changed;

    public LineageClassicHunter.Abstractions.Detection.DetectionSnapshot Detect() => Current;

    public void Raise() => Changed?.Invoke(this, new(Current, Current));
}

internal sealed class FakeTracker : LineageClassicHunter.Abstractions.Tracking.IMonsterTracker
{
    public TrackingSnapshot Current { get; set; } = TrackingSnapshot.Initial;

    public event EventHandler<TrackingChangedEventArgs>? Changed;

    public TrackingSnapshot Update() => Current;

    public void Raise() => Changed?.Invoke(this, new(Current, Current));
}

internal sealed class FakeProbe : IProcessResourceProbe
{
    public ProcessCounters Counters { get; set; } = new(TimeSpan.Zero, 100 * 1024 * 1024, 80 * 1024 * 1024, 20, 300);

    public Exception? Throw { get; set; }

    public ProcessCounters Read() => Throw is null ? Counters : throw Throw;
}

internal sealed class FakeSource(string name) : IPerformanceSource
{
    public string Name { get; } = name;

    public double Overruns { get; set; }

    public bool Fail { get; set; }

    public IReadOnlyList<PerformanceMetric> Sample() => Fail
        ? throw new InvalidOperationException("source failed")
        : [new(Name, "Runs", 10, "count"), new(Name, PerformanceMonitor.OverrunsMetric, Overruns, "count")];
}

/// <summary>A clock whose timestamps move only when told (and whose UTC time moves with them).</summary>
internal sealed class SteppingClock : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _ticks;

    public override DateTimeOffset GetUtcNow() => T.T0.AddTicks(_ticks);

    public void Advance(TimeSpan by) => _ticks += by.Ticks;
}
