using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.GameStateProvider.Tests;

internal sealed class FakeProcessMonitor : IProcessMonitor
{
    public GameProcessSnapshot Current { get; set; } = new(GameProcessStatus.NotRunning, null, [], "No matching game process is running.");

    public event EventHandler<GameProcessChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public void SetRunning(int processId = 100, bool restricted = false) =>
        Current = new GameProcessSnapshot(
            GameProcessStatus.Running,
            new GameProcessInfo(processId, "Game", 1, DateTimeOffset.UnixEpoch, null, ProcessBitness.Bit32, restricted, restricted ? "Access denied" : null),
            [],
            null);

    public GameProcessSnapshot Refresh() => Current;

    public bool SelectProcess(int processId) => false;

    public void ClearSelection()
    {
    }
}

internal sealed class FakeWindowTracker : IWindowTracker
{
    public GameWindowSnapshot Current { get; set; } = new(GameWindowStatus.NoProcess, null, "No game process is selected.");

    public event EventHandler<GameWindowChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public void SetAvailable(bool foreground = true, bool responding = true, GameWindowState state = GameWindowState.Normal) =>
        Current = new GameWindowSnapshot(
            GameWindowStatus.Available,
            new GameWindowInfo(0x10, 100, "Game", "GameClass", new ScreenRectangle(0, 0, 1040, 807), new ScreenRectangle(8, 31, 1024, 768), 96, state, true, foreground, responding),
            null);

    public GameWindowSnapshot Refresh() => Current;
}

internal sealed class FakeMemoryInspector : IMemoryInspector
{
    public MemoryInspectionSnapshot Current { get; set; } = MemoryInspectionSnapshot.Initial;

    public event EventHandler<MemoryInspectionChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public void SetAttached(params MemoryFieldReading[] fields) =>
        Current = new MemoryInspectionSnapshot(MemoryInspectionStatus.Attached, 100, ProcessBitness.Bit32, fields, null);

    public void SetAttachedWithMonsters(MemoryCollectionReading monsters) =>
        Current = new MemoryInspectionSnapshot(MemoryInspectionStatus.Attached, 100, ProcessBitness.Bit32, [], null) { Collections = [monsters] };

    public static MemoryCollectionItem Monster(int index, params MemoryFieldReading[] fields) =>
        new(index, 0x5000 + (ulong)(index * 0x100), fields);

    public static MemoryCollectionReading Collection(params MemoryCollectionItem[] items) =>
        new(GameStateFieldNames.MonstersCollection, MemoryFieldStatus.Valid, 0x4000, items.Length, items, 0, null);

    public MemoryInspectionSnapshot Refresh() => Current;

    public static MemoryFieldReading Valid(string name, object value, MemoryValueType type = MemoryValueType.Int32) =>
        new(name, type, 0x1000, value, MemoryFieldStatus.Valid, null);

    public static MemoryFieldReading Invalid(string name, MemoryFieldStatus status = MemoryFieldStatus.Unresolved) =>
        new(name, MemoryValueType.Int32, null, null, status, "broken chain");
}

/// <summary>Configurable provider for manager tests.</summary>
internal sealed class StubProvider(string name, GameDataSourceKind kind, int priority) : IGameStateDataProvider
{
    public string Name { get; } = name;

    public GameDataSourceKind Kind { get; } = kind;

    public int Priority { get; } = priority;

    public Func<GameStateContribution>? OnCollect { get; set; }

    public int CollectCount { get; private set; }

    public GameStateContribution Collect()
    {
        CollectCount++;
        return OnCollect?.Invoke() ?? GameStateContribution.Unavailable(Name, Kind, "not set");
    }

    public static ClientState RunningClient { get; } =
        new(true, 100, ProcessBitness.Bit32, true, new ScreenRectangle(0, 0, 1024, 768), true, false, true);
}

internal sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
