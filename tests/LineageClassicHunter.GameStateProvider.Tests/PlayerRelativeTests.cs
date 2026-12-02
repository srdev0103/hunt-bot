using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.GameStateProvider.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.GameStateProvider.Tests;

/// <summary>
/// Screen-only play (<c>GameState:PlayerRelativeWhenPositionUnknown</c>): when no provider knows the player's position
/// but the game window is available, the player is assumed at <see cref="PlayerRelative.Origin"/>, and the state says so.
/// </summary>
public sealed class PlayerRelativeTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly StubProvider _process = new("Process", GameDataSourceKind.Process, 100);
    private readonly StubProvider _memory = new("Memory", GameDataSourceKind.Memory, 200);

    public PlayerRelativeTests()
    {
        _process.OnCollect = () => new GameStateContribution("Process", GameDataSourceKind.Process, true, StubProvider.RunningClient, null, null, [], null);
        _memory.OnCollect = () => GameStateContribution.Unavailable("Memory", GameDataSourceKind.Memory, "Access denied.", []);
    }

    private GameState Refresh(bool playerRelative) =>
        new GameStateManager(
                [_process, _memory],
                _time,
                NullLogger<GameStateManager>.Instance,
                Options.Create(new GameStateSettings { PlayerRelativeWhenPositionUnknown = playerRelative }))
            .Refresh();

    [Fact]
    public void Enabled_WithoutAnyPosition_AssumesThePlayerAtTheOrigin_AndSaysSo()
    {
        var state = Refresh(playerRelative: true);

        Assert.Equal(PlayerRelative.Origin, state.Player.Position);
        Assert.Equal(GameDataSourceKind.PlayerRelative, state.ValueSources.Position);
        Assert.NotEqual(GameStateStatus.Unavailable, state.Status);
    }

    [Fact]
    public void Disabled_ByDefault_ThePositionStaysUnknown()
    {
        Assert.False(new GameStateSettings().PlayerRelativeWhenPositionUnknown);

        var state = Refresh(playerRelative: false);

        Assert.Null(state.Player.Position);
        Assert.Null(state.ValueSources.Position);
    }

    [Fact]
    public void ARealPosition_AlwaysWins()
    {
        var here = new WorldPosition(10, 20, 1);
        _memory.OnCollect = () => new GameStateContribution("Memory", GameDataSourceKind.Memory, true, null, new PlayerState { Position = here }, null, [], null);

        var state = Refresh(playerRelative: true);

        Assert.Equal(here, state.Player.Position);
        Assert.Equal(GameDataSourceKind.Memory, state.ValueSources.Position);
    }

    [Fact]
    public void WithoutAGameWindow_NothingIsAssumed()
    {
        var noWindow = StubProvider.RunningClient with { IsWindowAvailable = false, ClientArea = null };
        _process.OnCollect = () => new GameStateContribution("Process", GameDataSourceKind.Process, true, noWindow, null, null, [], null);

        var state = Refresh(playerRelative: true);

        Assert.Null(state.Player.Position);
    }

    [Fact]
    public void WithoutTheGameProcess_NothingIsAssumed()
    {
        _process.OnCollect = () => new GameStateContribution("Process", GameDataSourceKind.Process, false, ClientState.NotRunning, null, null, [], "Not running.");

        var state = Refresh(playerRelative: true);

        Assert.Null(state.Player.Position);
        Assert.Equal(GameStateStatus.Unavailable, state.Status);
    }

    [Fact]
    public void TheAssumedPosition_IsStable_SoRefreshesDoNotPublishChanges()
    {
        var manager = new GameStateManager(
            [_process, _memory],
            _time,
            NullLogger<GameStateManager>.Instance,
            Options.Create(new GameStateSettings { PlayerRelativeWhenPositionUnknown = true }));

        var first = manager.Refresh();
        var second = manager.Refresh();

        Assert.Same(first, second);
    }
}
