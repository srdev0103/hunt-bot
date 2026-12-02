using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.IntegrationTests.Harness;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>
/// Screen analysis through the real container (correction C7): the player's HP bar is drawn on the synthetic screen and
/// read by the real Screen Analysis Data Provider, then merged by the Game State Provider as a pair from one source.
/// </summary>
public sealed class ScreenAnalysisIntegrationTests
{
    [Fact]
    public async Task HpReadFromTheScreen_DrivesHealing_WhenMemoryHasNoHp()
    {
        await using var host = HunterHost.Create(exposure: WorldExposure.MemoryPlayer | WorldExposure.MemoryWithoutHp | WorldExposure.Screen | WorldExposure.ScreenHpBar);
        host.World.AddMonster(1, "Orc", 6, 0);
        await host.StartAsync();

        await HunterHost.WaitUntil(() => host.GameState.Current is { Status: GameStateStatus.Ready, Player.Hp: 100 }, "the screen HP makes the game state Ready");
        var state = host.GameState.Current;
        Assert.Equal(100, state.Player.MaxHp);
        Assert.Equal(GameDataSourceKind.ScreenAnalysis, state.ValueSources.Hp);
        Assert.Equal(GameDataSourceKind.Memory, state.ValueSources.Position);

        Assert.True(host.Session.Start().Accepted);
        host.World.SetPlayerHp(300); // 30 %: below the healing threshold (50 %), seen only on the screen.

        await HunterHost.WaitUntil(() => host.World.Heals > 0, "the heal key is pressed because of the screen reading");
        await HunterHost.WaitUntil(() => host.GameState.Current.Player.Hp == 100, "the healed bar is read back");
    }

    [Fact]
    public async Task WithHpInMemory_TheMemoryPairWins_AndTheScreenIsSupplementary()
    {
        await using var host = HunterHost.Create(exposure: WorldExposure.Memory | WorldExposure.Screen | WorldExposure.ScreenHpBar);
        await host.StartAsync();

        await HunterHost.WaitUntil(
            () => host.GameState.Current.Providers.Any(p => p is { Kind: GameDataSourceKind.ScreenAnalysis, IsAvailable: true }),
            "the screen analysis reads the bar");
        await HunterHost.WaitUntil(() => host.GameState.Current.Player.Hp == ScriptedWorld.MaxHp, "the game state has HP");

        var state = host.GameState.Current;
        Assert.Equal((ScriptedWorld.MaxHp, ScriptedWorld.MaxHp), (state.Player.Hp, state.Player.MaxHp)); // Memory's pair, not 100/100.
        Assert.Equal(GameDataSourceKind.Memory, state.ValueSources.Hp);
        Assert.Equal("HP 100 %", state.Providers.Single(p => p.Kind == GameDataSourceKind.ScreenAnalysis).Detail);
    }
}
