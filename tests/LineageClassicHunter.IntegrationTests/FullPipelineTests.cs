using System.Collections.Concurrent;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.IntegrationTests.Harness;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>
/// Data flow through every module (spec 5.1): game state → tracking → decision → hunting → automation → input,
/// and back through the game's reaction.
/// </summary>
public sealed class FullPipelineTests
{
    [Fact]
    public async Task Hunt_FindsApproachesAndKillsEveryMonster_EndToEnd()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 4, 0);
        host.World.AddMonster(2, "Goblin", -3, 3);
        host.World.AddMonster(3, "Skeleton", 0, -5);
        var transitions = new ConcurrentQueue<HuntingTransition>();
        host.Hunting.Changed += (_, e) => { foreach (var t in e.Transitions) { transitions.Enqueue(t); } };
        await host.StartAsync();

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "every monster is dead");
        await HunterHost.WaitUntil(() => host.Hunting.Current.Statistics.ConfirmedKills == 3, "the hunt has counted three confirmed kills");
        await HunterHost.WaitUntil(() => host.Hunting.Current.State == HuntingState.Searching, "the hunt searches for more");

        // The game saw real attacks (clicks on the monsters' feet) and real moves (clicks on the ground).
        Assert.True(host.World.Hits >= 9, $"Expected at least 9 hits (3 per monster), got {host.World.Hits}.");
        Assert.True(host.World.Moves > 0, "The player never moved: approach clicks are missing.");
        Assert.All(host.Input.Clicks, click => Assert.True(
            click.X >= FakeGameWindow.Client.X && click.X < FakeGameWindow.Client.X + FakeGameWindow.Client.Width
            && click.Y >= FakeGameWindow.Client.Y && click.Y < FakeGameWindow.Client.Y + FakeGameWindow.Client.Height,
            $"Click {click} is outside the game's client area."));
        Assert.Empty(host.Input.Keys); // Full HP: nothing to heal.

        // The specification's main cycle happened, in order (spec 7.2).
        var path = transitions.Select(t => (t.From, t.To)).ToList();
        AssertInOrder(path,
            (HuntingState.Idle, HuntingState.Searching),
            (HuntingState.Searching, HuntingState.Targeting),
            (HuntingState.Targeting, HuntingState.Attacking),
            (HuntingState.Attacking, HuntingState.Recovery),
            (HuntingState.Recovery, HuntingState.Searching));

        Assert.Equal(AutomationStatus.Executing, host.Automation.Current.Status); // Now patrolling.
        Assert.True((await host.Session.StopAsync(TestContext.Current.CancellationToken)).Accepted);
        var afterStop = host.Input.EventCount;
        await HunterHost.Idle(400);
        Assert.Equal(afterStop, host.Input.EventCount); // Stop means no more input.
        Assert.Equal(HuntingState.Stopped, host.Hunting.Current.State);
    }

    [Fact]
    public async Task LowHp_PressesTheHealKey_AndTheHuntContinues()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 6, 0);
        await host.StartAsync();
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.World.Moves > 0, "the player starts moving");

        host.World.SetPlayerHp(300); // Below HealHpRatio (0.5).

        await HunterHost.WaitUntil(() => host.World.Heals > 0, "the heal key is pressed");
        Assert.Contains(host.World.HealScanCode, host.Input.Keys);
        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "the hunt continues and kills the monster");
    }

    [Fact]
    public async Task Pause_StopsInput_AndResume_ContinuesWhereItLeftOff()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 6, 0);
        host.World.DamagePerHit = 0.05; // A long fight.
        await host.StartAsync();
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Hunting.Current.State == HuntingState.Attacking, "the hunt is attacking");

        Assert.True(host.Session.Pause().Accepted);
        await HunterHost.Idle(150); // Let an input that was already being sent finish.
        var paused = host.Input.EventCount;
        await HunterHost.Idle(500);

        Assert.Equal(paused, host.Input.EventCount);
        Assert.Equal(HuntingState.Paused, host.Hunting.Current.State);
        Assert.Equal(HuntingState.Attacking, host.Hunting.Current.ResumeState); // State preserved during the pause.
        Assert.Equal(1, host.World.AliveMonsters);

        Assert.True(host.Session.Resume().Accepted);
        await HunterHost.WaitUntil(() => host.Input.EventCount > paused, "input resumes");
        Assert.True(host.Hunting.Current.IsActive);
    }

    [Fact]
    public async Task FocusLost_StopsInput_UntilTheGameIsInFrontAgain()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 6, 0);
        host.World.DamagePerHit = 0.05;
        await host.StartAsync();
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Input.EventCount > 0, "input starts");

        host.Input.ForegroundWindow = 0x999; // The user clicked another window.
        await HunterHost.WaitUntil(() => host.Automation.Current.Status == AutomationStatus.WaitingForWindow, "automation waits for the game");
        await HunterHost.Idle(100);
        var before = host.Input.EventCount;
        await HunterHost.Idle(400);
        Assert.Equal(before, host.Input.EventCount);

        host.Input.ForegroundWindow = FakeGameWindow.Handle;
        await HunterHost.WaitUntil(() => host.Input.EventCount > before, "input resumes when the game is in front");
    }

    [Fact]
    public async Task TheAdvisorAndTheHuntAgree_OnTheTarget()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 8, 0);
        host.World.AddMonster(2, "Goblin", 2, 0); // Nearest: picked first.
        await host.StartAsync();

        var advisor = (IDecisionAdvisor)host.Services.GetService(typeof(IDecisionAdvisor))!;
        await HunterHost.WaitUntil(() => advisor.Current.Result?.Target is not null, "the advisor recommends a target");
        Assert.Equal("Goblin", advisor.Current.Result!.Target!.Name);

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Hunting.Current.Target is not null, "the hunt picks a target");
        Assert.Equal("Goblin", host.Hunting.Current.Target!.Name);
        Assert.Equal(GameStateStatus.Ready, host.GameState.Current.Status);
    }

    private static void AssertInOrder(List<(HuntingState From, HuntingState To)> path, params (HuntingState, HuntingState)[] expected)
    {
        var index = 0;
        foreach (var step in expected)
        {
            index = path.IndexOf(step, index);
            Assert.True(index >= 0, $"Transition {step} not found in order. Path: {string.Join(", ", path)}");
            index++;
        }
    }
}
