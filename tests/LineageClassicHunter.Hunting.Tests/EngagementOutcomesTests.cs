using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Tracking;

namespace LineageClassicHunter.Hunting.Tests;

/// <summary>The evidence rules that separate confirmed kills, probable kills and lost targets.</summary>
public sealed class EngagementOutcomesTests
{
    private const double Threshold = 0.5;

    private static TrackingSnapshot Tracked(params TrackedMonster[] monsters) => new(1, DateTimeOffset.UnixEpoch, monsters);

    private static EngagementOutcome Classify(
        TrackingSnapshot tracking,
        TrackedMonster? lastSeen,
        HuntingState state = HuntingState.Attacking,
        bool availableNow = true,
        bool availableLastTick = true,
        long? engaged = 1) =>
        EngagementOutcomes.Classify(state, engaged, tracking, lastSeen, availableNow, availableLastTick, Threshold);

    [Fact]
    public void NoEngagedTarget_IsNone() =>
        Assert.Equal(EngagementOutcome.None, Classify(Tracked(), Monsters.Orc(), engaged: null));

    [Fact]
    public void TargetStillTrackedAndAlive_IsNone() =>
        Assert.Equal(EngagementOutcome.None, Classify(Tracked(Monsters.Orc(hp: 0.1)), Monsters.Orc(hp: 0.2)));

    [Fact]
    public void TargetStillTrackedAndAlive_WhileTheGameStateIsUnavailable_IsLost() =>
        Assert.Equal(EngagementOutcome.Lost, Classify(Tracked(Monsters.Orc(hp: 0.1)), Monsters.Orc(hp: 0.1), availableNow: false));

    [Fact]
    public void TargetSeenDead_WhileTheGameStateIsUnavailable_IsStillAConfirmedKill() =>
        Assert.Equal(EngagementOutcome.ConfirmedKill, Classify(Tracked(Monsters.Orc(alive: false)), Monsters.Orc(hp: 0.1), availableNow: false));

    [Theory]
    [InlineData(false, 0.0)]  // Seen dead.
    [InlineData(true, 0.0)]   // Alive flag set but HP 0: still dead.
    public void SeenDeadWhileAttacking_IsAConfirmedKill(bool aliveFlag, double hp) =>
        Assert.Equal(EngagementOutcome.ConfirmedKill, Classify(Tracked(Monsters.Orc(alive: aliveFlag, hp: hp)), Monsters.Orc(hp: 0.3)));

    [Fact]
    public void LastSeenWithHpZero_ThenVanished_IsAConfirmedKill() =>
        Assert.Equal(EngagementOutcome.ConfirmedKill, Classify(Tracked(), Monsters.Orc(hp: 0)));

    [Theory]
    [InlineData(0.5)]   // At the threshold.
    [InlineData(0.2)]
    public void VanishedWhileAttacking_WithLowLastKnownHp_IsAProbableKill(double lastHp) =>
        Assert.Equal(EngagementOutcome.ProbableKill, Classify(Tracked(), Monsters.Orc(hp: lastHp)));

    [Fact]
    public void VanishedWhileAttacking_WithUnknownHp_IsAProbableKill() =>
        Assert.Equal(EngagementOutcome.ProbableKill, Classify(Tracked(), Monsters.Orc(hpUnknown: true)));

    [Fact]
    public void VanishedWhileAttacking_WithNoLastSeenRecord_IsAProbableKill() =>
        Assert.Equal(EngagementOutcome.ProbableKill, Classify(Tracked(), lastSeen: null));

    [Fact]
    public void VanishedWithHighLastKnownHp_IsLost() =>
        Assert.Equal(EngagementOutcome.Lost, Classify(Tracked(), Monsters.Orc(hp: 0.51)));

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void VanishedAroundAnUnavailableGameState_IsLost(bool now, bool lastTick) =>
        Assert.Equal(EngagementOutcome.Lost, Classify(Tracked(), Monsters.Orc(hp: 0.1), availableNow: now, availableLastTick: lastTick));

    [Theory]
    [InlineData(HuntingState.Targeting)]
    [InlineData(HuntingState.Recovery)]
    public void VanishedWhileNotAttacking_IsLost(HuntingState state) =>
        Assert.Equal(EngagementOutcome.Lost, Classify(Tracked(), Monsters.Orc(hp: 0.1), state));

    [Fact]
    public void DiedWhileNotAttacking_IsLost_NotOurKill() =>
        Assert.Equal(EngagementOutcome.Lost, Classify(Tracked(Monsters.Orc(alive: false)), Monsters.Orc(hp: 0.3), HuntingState.Targeting));

    [Fact]
    public void LastSeenRecordOfAnotherTarget_IsIgnored() =>
        Assert.Equal(EngagementOutcome.ProbableKill, Classify(Tracked(), Monsters.Orc(id: 2, hp: 1.0)));
}
