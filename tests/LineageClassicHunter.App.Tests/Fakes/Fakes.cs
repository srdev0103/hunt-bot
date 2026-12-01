using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.WindowsIntegration;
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

    public bool SelectProcess(int processId) => false;

    public void ClearSelection()
    {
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

    public void Publish(GameState next)
    {
        var previous = Current;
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

    public void Publish(TrackingSnapshot next)
    {
        var previous = Current;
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

    public void Publish(DecisionSnapshot next)
    {
        var previous = Current;
        Current = next;
        Changed?.Invoke(this, new DecisionChangedEventArgs(previous, next));
    }

    public DecisionSnapshot Evaluate() => Current;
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
