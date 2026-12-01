using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.GameStateProvider.Configuration;
using LineageClassicHunter.GameStateProvider.Providers;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.GameStateProvider.Tests;

public sealed class ProcessDataProviderTests
{
    private readonly FakeProcessMonitor _process = new();
    private readonly FakeWindowTracker _window = new();

    private ProcessDataProvider Create() => new(_process, _window);

    [Fact]
    public void NoProcess_IsUnavailable_WithNotRunningClient()
    {
        var contribution = Create().Collect();

        Assert.False(contribution.IsAvailable);
        Assert.Equal(ClientState.NotRunning, contribution.Client);
        Assert.Equal(GameDataSourceKind.Process, contribution.Kind);
    }

    [Fact]
    public void RunningWithWindow_MapsClientState()
    {
        _process.SetRunning(321);
        _window.SetAvailable(foreground: true);

        var contribution = Create().Collect();

        Assert.True(contribution.IsAvailable);
        var client = contribution.Client!;
        Assert.True(client.IsProcessRunning);
        Assert.Equal(321, client.ProcessId);
        Assert.Equal(ProcessBitness.Bit32, client.Bitness);
        Assert.True(client.IsWindowAvailable);
        Assert.Equal(1024, client.ClientArea!.Value.Width);
        Assert.True(client.IsForeground);
        Assert.True(client.IsResponding);
        Assert.Empty(contribution.Issues);
    }

    [Fact]
    public void RunningWithoutWindow_ReportsWarning()
    {
        _process.SetRunning();
        _window.Current = new GameWindowSnapshot(GameWindowStatus.NotFound, null, "No matching top-level window.");

        var contribution = Create().Collect();

        Assert.False(contribution.Client!.IsWindowAvailable);
        Assert.Contains(contribution.Issues, i => i.Subject == "Window" && i.Severity == ValidationSeverity.Warning);
    }

    [Fact]
    public void HungWindow_MinimizedWindow_AndRestrictedProcess_AreReported()
    {
        _process.SetRunning(restricted: true);
        _window.SetAvailable(responding: false, state: GameWindowState.Minimized);

        var contribution = Create().Collect();

        Assert.True(contribution.Client!.IsMinimized);
        Assert.False(contribution.Client.IsResponding);
        Assert.Contains(contribution.Issues, i => i.Subject == "Process");
        Assert.Contains(contribution.Issues, i => i.Message.Contains("not responding", StringComparison.Ordinal));
    }
}

public sealed class MemoryDataProviderTests
{
    private readonly FakeMemoryInspector _memory = new();

    [Fact]
    public void NotAttached_IsUnavailable()
    {
        _memory.Current = new MemoryInspectionSnapshot(MemoryInspectionStatus.NoProcess, null, ProcessBitness.Unknown, [], "No game process is selected.");

        var contribution = new MemoryDataProvider(_memory).Collect();

        Assert.False(contribution.IsAvailable);
        Assert.Empty(contribution.Issues);
    }

    [Fact]
    public void AccessDenied_IsUnavailable_WithWarning()
    {
        _memory.Current = new MemoryInspectionSnapshot(MemoryInspectionStatus.AccessDenied, 100, ProcessBitness.Bit32, [], "denied");

        var contribution = new MemoryDataProvider(_memory).Collect();

        Assert.False(contribution.IsAvailable);
        Assert.Contains("AccessDenied", Assert.Single(contribution.Issues).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConventionNamedFields_MapToPlayerState()
    {
        _memory.SetAttached(
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerName, "Knight", MemoryValueType.Utf16String),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerLevel, (byte)45, MemoryValueType.Byte),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerHp, 850),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerMaxHp, (ushort)1000, MemoryValueType.UInt16),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerMp, 120.6f, MemoryValueType.Float),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerMaxMp, 300L, MemoryValueType.Int64),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerX, 32_801.5f, MemoryValueType.Float),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerY, 32_790, MemoryValueType.Int32),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerMapId, 4),
            FakeMemoryInspector.Valid("Analysis.SomethingElse", 1));

        var contribution = new MemoryDataProvider(_memory).Collect();
        var player = contribution.Player!;

        Assert.True(contribution.IsAvailable);
        Assert.Equal("Knight", player.Name);
        Assert.Equal(45, player.Level);
        Assert.Equal(850, player.Hp);
        Assert.Equal(1000, player.MaxHp);
        Assert.Equal(121, player.Mp); // Rounded.
        Assert.Equal(300, player.MaxMp);
        Assert.Equal(new WorldPosition(32_801.5, 32_790, 4), player.Position);
        Assert.Equal(0.85, player.HpRatio);
        Assert.Empty(contribution.Issues);
    }

    [Fact]
    public void InvalidFields_AreSkipped_AndReported()
    {
        _memory.SetAttached(
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerHp, 850),
            FakeMemoryInspector.Invalid(GameStateFieldNames.PlayerMaxHp, MemoryFieldStatus.OutOfRange),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerX, 1f, MemoryValueType.Float));

        var contribution = new MemoryDataProvider(_memory).Collect();

        Assert.Equal(850, contribution.Player!.Hp);
        Assert.Null(contribution.Player.MaxHp);
        Assert.Null(contribution.Player.Position); // Y missing: no partial position.
        Assert.Contains(contribution.Issues, i => i.Subject == GameStateFieldNames.PlayerMaxHp);
    }

    [Fact]
    public void MonstersCollection_MapsToMonsterStates()
    {
        _memory.SetAttachedWithMonsters(FakeMemoryInspector.Collection(
            FakeMemoryInspector.Monster(
                0,
                FakeMemoryInspector.Valid(MonsterFieldNames.Id, 501u, MemoryValueType.UInt32),
                FakeMemoryInspector.Valid(MonsterFieldNames.Name, "Orc", MemoryValueType.Utf8String),
                FakeMemoryInspector.Valid(MonsterFieldNames.X, 10.5f, MemoryValueType.Float),
                FakeMemoryInspector.Valid(MonsterFieldNames.Y, 20f, MemoryValueType.Float),
                FakeMemoryInspector.Valid(MonsterFieldNames.MapId, 4),
                FakeMemoryInspector.Valid(MonsterFieldNames.Hp, 30),
                FakeMemoryInspector.Valid(MonsterFieldNames.MaxHp, 120)),
            FakeMemoryInspector.Monster(
                1,
                FakeMemoryInspector.Valid(MonsterFieldNames.X, 1f, MemoryValueType.Float),
                FakeMemoryInspector.Valid(MonsterFieldNames.Y, 2f, MemoryValueType.Float),
                FakeMemoryInspector.Valid(MonsterFieldNames.HpPercent, (byte)0, MemoryValueType.Byte))));

        var monsters = new MemoryDataProvider(_memory).Collect().Monsters!;

        Assert.Equal(new MonsterState(501, "Orc", new WorldPosition(10.5, 20, 4), 0.25, true), monsters[0]);
        Assert.Equal(0x5100, monsters[1].Id); // No Id field: the element address identifies the monster.
        Assert.Equal(0, monsters[1].HpRatio);
        Assert.False(monsters[1].IsAlive);
    }

    [Fact]
    public void MonstersWithoutValidCoordinates_AreSkipped_AndReported()
    {
        _memory.SetAttachedWithMonsters(FakeMemoryInspector.Collection(
            FakeMemoryInspector.Monster(0, FakeMemoryInspector.Valid(MonsterFieldNames.X, 1f, MemoryValueType.Float)),
            FakeMemoryInspector.Monster(1, FakeMemoryInspector.Valid(MonsterFieldNames.X, 1f, MemoryValueType.Float), FakeMemoryInspector.Invalid(MonsterFieldNames.Y)),
            FakeMemoryInspector.Monster(2, FakeMemoryInspector.Valid(MonsterFieldNames.X, 1f, MemoryValueType.Float), FakeMemoryInspector.Valid(MonsterFieldNames.Y, 2f, MemoryValueType.Float))));

        var contribution = new MemoryDataProvider(_memory).Collect();

        Assert.Single(contribution.Monsters!);
        Assert.Contains(contribution.Issues, i => i.Message.Contains("2 monster entries skipped", StringComparison.Ordinal));
    }

    [Fact]
    public void InvalidMonstersCollection_SuppliesNoMonsters_AndWarns()
    {
        _memory.SetAttachedWithMonsters(new MemoryCollectionReading(GameStateFieldNames.MonstersCollection, MemoryFieldStatus.Unresolved, null, 0, [], 0, "Null pointer"));

        var contribution = new MemoryDataProvider(_memory).Collect();

        Assert.Null(contribution.Monsters);
        Assert.Contains(contribution.Issues, i => i.Subject == GameStateFieldNames.MonstersCollection);
    }

    [Fact]
    public void NoMonstersCollection_SuppliesNoMonsters()
    {
        _memory.SetAttached(FakeMemoryInspector.Valid(GameStateFieldNames.PlayerHp, 1));

        Assert.Null(new MemoryDataProvider(_memory).Collect().Monsters);
    }

    [Fact]
    public void ValueTooLargeForInt32_IsReported()
    {
        _memory.SetAttached(FakeMemoryInspector.Valid(GameStateFieldNames.PlayerHp, 5_000_000_000L, MemoryValueType.Int64));

        var contribution = new MemoryDataProvider(_memory).Collect();

        Assert.Null(contribution.Player!.Hp);
        Assert.Contains(contribution.Issues, i => i.Message.Contains("32-bit", StringComparison.Ordinal));
    }
}

public sealed class SimulatedGameDataProviderTests
{
    private static SimulatedGameDataProvider Create(ManualTimeProvider time, int monsters = 5, int seed = 1) =>
        new(Options.Create(new GameStateSettings { SimulatedMonsterCount = monsters, SimulationSeed = seed }), time);

    [Fact]
    public void ProducesACompleteValidWorld()
    {
        var contribution = Create(new ManualTimeProvider()).Collect();

        Assert.True(contribution.IsAvailable);
        Assert.Equal(GameDataSourceKind.Simulation, contribution.Kind);
        Assert.True(contribution.Client!.IsProcessRunning);
        Assert.Equal(SimulatedGameDataProvider.PlayerName, contribution.Player!.Name);
        Assert.Equal(1000, contribution.Player.Hp); // t = 0: full HP.
        Assert.Equal(5, contribution.Monsters!.Count);
        Assert.All(contribution.Monsters, m => Assert.InRange(m.HpRatio!.Value, 0, 1));
    }

    [Fact]
    public void SameSeedAndTime_GiveIdenticalWorlds()
    {
        var timeA = new ManualTimeProvider();
        var timeB = new ManualTimeProvider();
        var a = Create(timeA);
        var b = Create(timeB);
        timeA.Advance(TimeSpan.FromSeconds(12.5));
        timeB.Advance(TimeSpan.FromSeconds(12.5));

        var worldA = a.Collect();
        var worldB = b.Collect();

        Assert.Equal(worldA.Player, worldB.Player);
        Assert.Equal(worldA.Monsters!, worldB.Monsters!);
    }

    [Fact]
    public void DifferentSeeds_GiveDifferentLayouts()
    {
        var a = Create(new ManualTimeProvider(), seed: 1).Collect();
        var b = Create(new ManualTimeProvider(), seed: 2).Collect();

        Assert.NotEqual(a.Monsters!.Select(m => m.Position), b.Monsters!.Select(m => m.Position));
    }

    [Fact]
    public void WorldEvolvesOverTime_WithinBounds()
    {
        var time = new ManualTimeProvider();
        var provider = Create(time);
        var start = provider.Collect();

        time.Advance(TimeSpan.FromSeconds(15)); // Half an HP period: lowest HP.
        var later = provider.Collect();

        Assert.Equal(700, later.Player!.Hp);
        Assert.NotEqual(start.Player!.Position, later.Player.Position);
        // Anchors are within ±15 of the centre per axis and wander at most 4 units: < 26 in total.
        Assert.All(later.Monsters!, m => Assert.True(m.Position.DistanceTo(SimulatedGameDataProvider.Center) < 26));
    }
}
