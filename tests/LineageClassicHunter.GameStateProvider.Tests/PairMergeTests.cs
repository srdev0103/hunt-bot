using LineageClassicHunter.Abstractions.GameState;
using Microsoft.Extensions.Logging.Abstractions;

namespace LineageClassicHunter.GameStateProvider.Tests;

/// <summary>
/// HP/MaxHp and MP/MaxMp are merged as pairs from one provider (correction C7, D62), and the state says which kind of
/// provider supplied them (<see cref="GameState.ValueSources"/>), so screen percentages are never mixed with memory values.
/// </summary>
public sealed class PairMergeTests
{
    private static readonly WorldPosition Here = new(10, 20, 1);

    private readonly ManualTimeProvider _time = new();
    private readonly StubProvider _process = new("Process", GameDataSourceKind.Process, 100);
    private readonly StubProvider _memory = new("Memory", GameDataSourceKind.Memory, 200);
    private readonly StubProvider _screen = new("Screen", GameDataSourceKind.ScreenAnalysis, 50);

    public PairMergeTests()
    {
        _process.OnCollect = () => new GameStateContribution("Process", GameDataSourceKind.Process, true, StubProvider.RunningClient, null, null, [], null);
        _screen.OnCollect = () => Player(_screen, new PlayerState { Hp = 35, MaxHp = 100, Mp = 60, MaxMp = 100 });
    }

    private static GameStateContribution Player(StubProvider provider, PlayerState player) =>
        new(provider.Name, provider.Kind, true, null, player, null, [], null);

    private GameState Refresh() => new GameStateManager([_process, _memory, _screen], _time, NullLogger<GameStateManager>.Instance).Refresh();

    [Fact]
    public void ACompleteMemoryPair_Wins_OverTheScreenPercentage()
    {
        _memory.OnCollect = () => Player(_memory, new PlayerState { Hp = 800, MaxHp = 1000, Position = Here });

        var state = Refresh();

        Assert.Equal((800, 1000), (state.Player.Hp, state.Player.MaxHp));
        Assert.Equal(new PlayerValueSources(GameDataSourceKind.Memory, GameDataSourceKind.ScreenAnalysis, GameDataSourceKind.Memory), state.ValueSources);
        Assert.Equal((60, 100), (state.Player.Mp, state.Player.MaxMp)); // MP only from the screen: its own pair.
    }

    [Fact]
    public void MemoryHpWithoutMaxHp_IsNotMixedWithTheScreensMaximum_TheScreenPairIsUsed()
    {
        _memory.OnCollect = () => Player(_memory, new PlayerState { Hp = 800, Position = Here });

        var state = Refresh();

        Assert.Equal((35, 100), (state.Player.Hp, state.Player.MaxHp)); // Not 800/100.
        Assert.Equal(0.35, state.Player.HpRatio);
        Assert.Equal(GameDataSourceKind.ScreenAnalysis, state.ValueSources.Hp);
        Assert.Contains(state.Issues, i => i is { Severity: ValidationSeverity.Warning, Subject: "Player.Hp" } && i.Message.Contains("incomplete or implausible", StringComparison.Ordinal));
        Assert.Equal(GameStateStatus.Ready, state.Status);
    }

    [Fact]
    public void AnImplausibleMemoryPair_FallsBackToTheScreenPair()
    {
        _memory.OnCollect = () => Player(_memory, new PlayerState { Hp = 800, MaxHp = 0, Position = Here });

        var state = Refresh();

        Assert.Equal((35, 100), (state.Player.Hp, state.Player.MaxHp));
        Assert.DoesNotContain(state.Issues, i => i.Severity == ValidationSeverity.Error); // The bad pair was never used.
    }

    [Fact]
    public void WithoutAnyCompletePair_TheHighestPriorityValuesAreKept_AndValidationReportsThem()
    {
        _screen.OnCollect = () => Player(_screen, new PlayerState());
        _memory.OnCollect = () => Player(_memory, new PlayerState { Hp = 800, MaxHp = 0, Position = Here });

        var state = Refresh();

        Assert.Equal(800, state.Player.Hp);
        Assert.Null(state.Player.MaxHp); // Rejected by validation...
        Assert.Contains(state.Issues, i => i is { Severity: ValidationSeverity.Error, Subject: "Player.MaxHp" });
        Assert.Equal(GameStateStatus.Partial, state.Status);
    }

    [Fact]
    public void AValueRemovedByValidation_HasNoSource()
    {
        _screen.OnCollect = () => Player(_screen, new PlayerState());
        _memory.OnCollect = () => Player(_memory, new PlayerState { Hp = -5, MaxHp = 100, Position = Here });

        var state = Refresh();

        Assert.Null(state.Player.Hp);
        Assert.Null(state.ValueSources.Hp);
        Assert.Equal(GameDataSourceKind.Memory, state.ValueSources.Position);
    }

    [Fact]
    public void ValueSources_AreContent_AChangeOfSourcePublishesANewState()
    {
        _memory.OnCollect = () => Player(_memory, new PlayerState { Hp = 35, MaxHp = 100, Position = Here });
        var manager = new GameStateManager([_process, _memory, _screen], _time, NullLogger<GameStateManager>.Instance);
        var first = manager.Refresh();

        _memory.OnCollect = () => Player(_memory, new PlayerState { Position = Here }); // Same numbers, now from the screen.
        var second = manager.Refresh();

        Assert.Equal((first.Player.Hp, first.Player.MaxHp), (second.Player.Hp, second.Player.MaxHp));
        Assert.NotEqual(first.Sequence, second.Sequence);
        Assert.Equal(GameDataSourceKind.ScreenAnalysis, second.ValueSources.Hp);
    }
}
