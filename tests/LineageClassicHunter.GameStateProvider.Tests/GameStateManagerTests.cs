using LineageClassicHunter.Abstractions.GameState;
using Microsoft.Extensions.Logging.Abstractions;

using GameStateModel = LineageClassicHunter.Abstractions.GameState.GameState;

namespace LineageClassicHunter.GameStateProvider.Tests;

public sealed class GameStateManagerTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly StubProvider _process = new("Process", GameDataSourceKind.Process, 100);
    private readonly StubProvider _memory = new("Memory", GameDataSourceKind.Memory, 200);
    private readonly StubProvider _screen = new("Screen", GameDataSourceKind.ScreenAnalysis, 50);

    private static readonly WorldPosition Here = new(10, 20, 1);

    public GameStateManagerTests()
    {
        _process.OnCollect = () => new GameStateContribution("Process", GameDataSourceKind.Process, true, StubProvider.RunningClient, null, null, [], null);
        _memory.OnCollect = () => Contribution("Memory", GameDataSourceKind.Memory, new PlayerState { Hp = 850, MaxHp = 1000, Position = Here });
    }

    private static GameStateContribution Contribution(string name, GameDataSourceKind kind, PlayerState? player = null, IReadOnlyList<MonsterState>? monsters = null) =>
        new(name, kind, true, null, player, monsters, [], null);

    private GameStateManager Create(params IGameStateDataProvider[] providers) =>
        new(providers.Length == 0 ? [_process, _memory] : providers, _time, NullLogger<GameStateManager>.Instance);

    [Fact]
    public void Initial_IsUnavailable_WithSequenceZero()
    {
        var current = Create().Current;

        Assert.Equal(0, current.Sequence);
        Assert.Equal(GameStateStatus.Unavailable, current.Status);
    }

    [Fact]
    public void Refresh_MergesClientAndPlayer_IntoReadyState()
    {
        var state = Create().Refresh();

        Assert.Equal(GameStateStatus.Ready, state.Status);
        Assert.Equal(1, state.Sequence);
        Assert.Equal(_time.GetUtcNow(), state.Timestamp);
        Assert.Equal(100, state.Client.ProcessId);
        Assert.Equal(850, state.Player.Hp);
        Assert.Equal(2, state.Providers.Count);
        Assert.Equal("Memory", state.Providers[0].Name); // Highest priority first.
    }

    [Fact]
    public void Merge_HigherPriorityWins_PerValue_AndLowerPriorityFillsGaps()
    {
        // Memory (200) supplies HP; screen analysis (50) supplies HP and Name. Memory HP wins; Name comes from screen.
        _screen.OnCollect = () => Contribution("Screen", GameDataSourceKind.ScreenAnalysis, new PlayerState { Hp = 1, Name = "FromScreen" });

        var state = Create(_process, _memory, _screen).Refresh();

        Assert.Equal(850, state.Player.Hp);
        Assert.Equal("FromScreen", state.Player.Name);
    }

    [Fact]
    public void Merge_UnavailableProvidersAreIgnored_ButListed()
    {
        _memory.OnCollect = () => GameStateContribution.Unavailable("Memory", GameDataSourceKind.Memory, "not attached");
        _screen.OnCollect = () => Contribution("Screen", GameDataSourceKind.ScreenAnalysis, new PlayerState { Hp = 500 });

        var state = Create(_process, _memory, _screen).Refresh();

        Assert.Equal(500, state.Player.Hp);
        Assert.False(state.Providers.Single(p => p.Name == "Memory").IsAvailable);
        Assert.Equal(GameStateStatus.Partial, state.Status); // MaxHp/position missing.
    }

    [Fact]
    public void Merge_MonstersComeFromHighestPriorityProviderThatHasThem()
    {
        var fromScreen = new[] { new MonsterState(1, "Orc", Here, 1, true) };
        _screen.OnCollect = () => Contribution("Screen", GameDataSourceKind.ScreenAnalysis, monsters: fromScreen);

        var state = Create(_process, _memory, _screen).Refresh();

        Assert.Equal(fromScreen, state.Monsters);
    }

    [Fact]
    public void NoGameProcess_IsUnavailable()
    {
        _process.OnCollect = () => new GameStateContribution("Process", GameDataSourceKind.Process, false, ClientState.NotRunning, null, null, [], "not running");
        _memory.OnCollect = () => GameStateContribution.Unavailable("Memory", GameDataSourceKind.Memory, "no process");

        Assert.Equal(GameStateStatus.Unavailable, Create().Refresh().Status);
    }

    [Fact]
    public void MissingWindow_OrCorePlayerData_IsPartial()
    {
        _process.OnCollect = () => new GameStateContribution("Process", GameDataSourceKind.Process, true, StubProvider.RunningClient with { IsWindowAvailable = false }, null, null, [], null);

        Assert.Equal(GameStateStatus.Partial, Create().Refresh().Status);
    }

    [Fact]
    public void Validation_RemovesImpossibleValues_AndMarksPartial()
    {
        _memory.OnCollect = () => Contribution("Memory", GameDataSourceKind.Memory, new PlayerState { Hp = -5, MaxHp = 1000, Position = new WorldPosition(double.NaN, 1) });

        var state = Create().Refresh();

        Assert.Null(state.Player.Hp);
        Assert.Null(state.Player.Position);
        Assert.Equal(1000, state.Player.MaxHp);
        Assert.True(state.HasErrors);
        Assert.Contains(state.Issues, i => i.Subject == "Player.Hp" && i.Severity == ValidationSeverity.Error);
        Assert.Contains(state.Issues, i => i.Subject == "Player.Position");
        Assert.Equal(GameStateStatus.Partial, state.Status);
    }

    [Fact]
    public void Validation_HpAboveMax_IsAWarningOnly()
    {
        _memory.OnCollect = () => Contribution("Memory", GameDataSourceKind.Memory, new PlayerState { Hp = 1200, MaxHp = 1000, Position = Here });

        var state = Create().Refresh();

        Assert.Equal(1200, state.Player.Hp);
        Assert.Equal(GameStateStatus.Ready, state.Status);
        Assert.Contains(state.Issues, i => i.Severity == ValidationSeverity.Warning && i.Subject == "Player.Hp");
    }

    [Theory]
    [InlineData(10, 0, 1, 1, "Player.MaxHp")]
    [InlineData(10, 10, -1, 1, "Player.Mp")]
    [InlineData(10, 10, 1, 0, "Player.Level")]
    public void Validation_RejectsOtherImpossibleValues(int hp, int maxHp, int mp, int level, string subject)
    {
        _memory.OnCollect = () => Contribution("Memory", GameDataSourceKind.Memory, new PlayerState { Hp = hp, MaxHp = maxHp, Mp = mp, MaxMp = 100, Level = level, Position = Here });

        var state = Create().Refresh();

        Assert.Contains(state.Issues, i => i.Subject == subject && i.Severity == ValidationSeverity.Error);
    }

    [Fact]
    public void Validation_DropsBadMonsters_AndDuplicates()
    {
        _screen.OnCollect = () => Contribution("Screen", GameDataSourceKind.ScreenAnalysis, monsters:
        [
            new MonsterState(1, "Ok", Here, 0.5, true),
            new MonsterState(2, "NaN", new WorldPosition(double.NaN, 0), 0.5, true),
            new MonsterState(3, "BadHp", Here, 1.5, true),
            new MonsterState(1, "Dup", Here, 0.5, true),
        ]);

        var state = Create(_process, _memory, _screen).Refresh();

        Assert.Equal("Ok", Assert.Single(state.Monsters).Name);
        Assert.Equal(3, state.Issues.Count(i => i.Subject.StartsWith("Monster[", StringComparison.Ordinal)));
    }

    [Fact]
    public void Refresh_WithoutContentChange_DoesNotPublish()
    {
        var manager = Create();
        var events = 0;
        manager.Changed += (_, _) => events++;

        var first = manager.Refresh();
        _time.Advance(TimeSpan.FromSeconds(1));
        var second = manager.Refresh();

        Assert.Equal(1, events);
        Assert.Same(first, second);
        Assert.Equal(1, second.Sequence);
    }

    [Fact]
    public void ContentChange_PublishesWithNextSequence()
    {
        var hp = 850;
        _memory.OnCollect = () => Contribution("Memory", GameDataSourceKind.Memory, new PlayerState { Hp = hp, MaxHp = 1000, Position = Here });
        var manager = Create();
        GameStateChangedEventArgs? last = null;
        manager.Changed += (_, e) => last = e;
        manager.Refresh();

        hp = 700;
        _time.Advance(TimeSpan.FromSeconds(1));
        var state = manager.Refresh();

        Assert.Equal(2, state.Sequence);
        Assert.Equal(700, state.Player.Hp);
        Assert.Equal(850, last!.Previous.Player.Hp);
        Assert.Same(state, last.Current);
    }

    [Fact]
    public void FailingProvider_IsIsolated_AndReportedAsAWarning()
    {
        _screen.OnCollect = () => throw new InvalidOperationException("camera unplugged");

        var state = Create(_process, _memory, _screen).Refresh();

        Assert.Equal(850, state.Player.Hp); // Other providers still contribute.
        Assert.False(state.Providers.Single(p => p.Name == "Screen").IsAvailable);
        Assert.Contains(state.Issues, i => i.Subject == "Screen" && i.Severity == ValidationSeverity.Warning
            && i.Message.Contains("camera unplugged", StringComparison.Ordinal));
        // Phase 10 change: a failing supplementary provider no longer blocks Ready when the others supply valid core data.
        Assert.Equal(GameStateStatus.Ready, state.Status);
    }

    [Fact]
    public void FailingSoleProvider_LeavesTheStateNotReady()
    {
        _memory.OnCollect = () => throw new InvalidOperationException("memory unreadable");

        var state = Create(_process, _memory).Refresh(); // Memory is the only source of player data.

        Assert.Null(state.Player.Hp);
        Assert.NotEqual(GameStateStatus.Ready, state.Status);
    }

    [Fact]
    public void ProviderIssues_AreCarriedIntoTheState()
    {
        _process.OnCollect = () => new GameStateContribution("Process", GameDataSourceKind.Process, true, StubProvider.RunningClient, null, null,
            [new StateValidationIssue(ValidationSeverity.Warning, "Window", "not responding")], null);

        Assert.Contains(Create().Refresh().Issues, i => i.Message == "not responding");
    }

    [Fact]
    public void SubscriberException_DoesNotBreakRefresh()
    {
        var manager = Create();
        GameStateModel? received = null;
        manager.Changed += (_, _) => throw new InvalidOperationException("boom");
        manager.Changed += (_, e) => received = e.Current;

        var state = manager.Refresh();

        Assert.Same(state, received);
    }

    [Fact]
    public void WorldPosition_DistanceTo_RespectsMaps()
    {
        Assert.Equal(5, new WorldPosition(0, 0, 1).DistanceTo(new WorldPosition(3, 4, 1)));
        Assert.Null(new WorldPosition(0, 0, 1).DistanceTo(new WorldPosition(3, 4, 2)));
        Assert.Equal(5, new WorldPosition(0, 0).DistanceTo(new WorldPosition(3, 4, 2)));
    }
}
