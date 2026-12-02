using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.IntegrationTests.Harness;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>
/// Confirmed kills, probable kills and lost targets through the real container (correction C2): each ending of an
/// engagement is counted in exactly one statistic, from the evidence the game provides.
/// </summary>
public sealed class KillStatisticsTests
{
    private static (int Confirmed, int Probable, int Lost) Counts(HunterHost host)
    {
        var statistics = host.Hunting.Current.Statistics;
        return (statistics.ConfirmedKills, statistics.ProbableKills, statistics.TargetsLost);
    }

    private static async Task<HunterHost> AttackingAsync(Action<ScriptedWorld> setUp)
    {
        var host = HunterHost.Create();
        try
        {
            setUp(host.World);
            await host.StartAsync();
            Assert.True(host.Session.Start().Accepted);
            await HunterHost.WaitUntil(() => host.Hunting.Current.State == HuntingState.Attacking && host.World.Hits > 1, "the monster is being attacked");
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    [Fact]
    public async Task MonsterSeenDead_IsAConfirmedKill()
    {
        await using var host = await AttackingAsync(world => world.AddMonster(1, "Orc", 2, 0));

        await HunterHost.WaitUntil(() => Counts(host) != (0, 0, 0), "the engagement ends");
        await HunterHost.Idle(200);

        Assert.Equal((1, 0, 0), Counts(host));
    }

    [Fact]
    public async Task MonsterRemovedTheMomentItDies_IsAProbableKill_NotAConfirmedOne()
    {
        await using var host = await AttackingAsync(world =>
        {
            world.RemoveDeadMonsters = true;
            world.DamagePerHit = 0.1; // Ten hits: the low HP before removal is certainly observed.
            world.AddMonster(1, "Orc", 2, 0);
        });

        await HunterHost.WaitUntil(() => host.World.Kills == 1, "the world removes the dead monster");
        await HunterHost.WaitUntil(() => Counts(host) != (0, 0, 0), "the engagement ends");
        await HunterHost.Idle(200);

        Assert.Equal((0, 1, 0), Counts(host));
        Assert.Equal(1, host.Hunting.Current.Statistics.EstimatedKills);
    }

    [Fact]
    public async Task GameStateUnavailableDuringAnAttack_LosesTheTarget_WithoutCountingAKill()
    {
        await using var host = await AttackingAsync(world =>
        {
            world.DamagePerHit = 0.02; // A long fight.
            world.AddMonster(1, "Orc", 2, 0);
        });

        host.World.Available = false;
        await HunterHost.WaitUntil(() => host.Hunting.Current.Statistics.TargetsLost == 1, "the target is counted as lost");
        Assert.Equal((0, 0, 1), Counts(host));

        // The game comes back: the same monster is engaged again and this time seen dead.
        host.World.Available = true;
        host.World.DamagePerHit = 0.34;
        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "the monster is killed after the game came back");
        await HunterHost.WaitUntil(() => host.Hunting.Current.Statistics.ConfirmedKills == 1, "the kill is confirmed");
        Assert.Equal((1, 0, 1), Counts(host));
    }

    [Fact]
    public async Task MonsterDespawningAtHighHp_IsLost()
    {
        await using var host = await AttackingAsync(world =>
        {
            world.DamagePerHit = 0.01;
            world.AddMonster(1, "Orc", 2, 0);
        });

        host.World.RemoveMonster(1);
        await HunterHost.WaitUntil(() => Counts(host) != (0, 0, 0), "the engagement ends");
        await HunterHost.Idle(200);

        Assert.Equal((0, 0, 1), Counts(host));
    }
}
