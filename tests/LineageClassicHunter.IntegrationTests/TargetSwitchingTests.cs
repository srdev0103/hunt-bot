using System.Collections.Concurrent;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.IntegrationTests.Harness;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>
/// Stuck-target handling through the real container (correction C1): a legitimate fight against a monster whose HP the
/// application cannot read is not abandoned by the short stuck timeout, while an unhittable one is still given up after
/// the configured <c>Decision:UnknownHpAttackTimeoutSeconds</c>.
/// </summary>
public sealed class TargetSwitchingTests
{
    private const string AbandonedReason = "without evidence of damage";

    [Fact]
    public async Task UnknownHpMonster_LongerThanTheStuckTimeout_IsFoughtToTheEnd()
    {
        await using var host = HunterHost.Create(new Dictionary<string, string?>
        {
            ["Decision:StuckTimeoutSeconds"] = "0.5",
            ["Decision:UnknownHpAttackTimeoutSeconds"] = "20",
        });
        host.World.ReportMonsterHp = false;
        host.World.DamagePerHit = 0.06; // 17 hits at ~10 per second: about 3–4 times the stuck timeout.
        host.World.AddMonster(1, "Orc", 2, 0);
        var reasons = RecordReasons(host);
        await host.StartAsync();

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "the unknown-HP monster is dead");

        Assert.True(host.World.Hits >= 17, $"Expected at least 17 hits, got {host.World.Hits}.");
        Assert.DoesNotContain(reasons, r => r.Reason.Contains("abandoned", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnhittableUnknownHpMonster_IsAbandonedAfterTheConfiguredTimeout_NotBefore()
    {
        const double timeoutSeconds = 1.5;
        await using var host = HunterHost.Create(new Dictionary<string, string?>
        {
            ["Decision:StuckTimeoutSeconds"] = "0.3",
            ["Decision:UnknownHpAttackTimeoutSeconds"] = "1.5",
        });
        host.World.ReportMonsterHp = false;
        host.World.DamagePerHit = 0; // Hits land but never hurt.
        host.World.AddMonster(1, "Orc", 2, 0);
        var reasons = RecordReasons(host);
        await host.StartAsync();

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => reasons.Any(r => r.Reason.Contains(AbandonedReason, StringComparison.Ordinal)), "the target is abandoned");

        var firstAttack = reasons.First(r => r.State == HuntingState.Attacking).At;
        var abandonedAt = reasons.First(r => r.Reason.Contains(AbandonedReason, StringComparison.Ordinal)).At;
        Assert.True(
            (abandonedAt - firstAttack).TotalSeconds >= timeoutSeconds - 0.25,
            $"Abandoned {(abandonedAt - firstAttack).TotalSeconds:0.00} s after the first attack; the limit is {timeoutSeconds} s.");
        Assert.True(host.World.Hits > 0, "The monster was never attacked.");
        Assert.Equal(1, host.World.AliveMonsters);

        // Ignored afterwards: the hunt goes back to searching instead of attacking it again.
        await HunterHost.WaitUntil(() => host.Hunting.Current.State == HuntingState.Searching, "the hunt searches again");
    }

    private static ConcurrentQueue<(DateTimeOffset At, HuntingState State, string Reason)> RecordReasons(HunterHost host)
    {
        var reasons = new ConcurrentQueue<(DateTimeOffset, HuntingState, string)>();
        host.Hunting.Changed += (_, e) => reasons.Enqueue((e.Current.Timestamp, e.Current.State, e.Current.Reason));
        return reasons;
    }
}
