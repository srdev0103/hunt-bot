using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Decision.Configuration;
using static LineageClassicHunter.Decision.Tests.World;

namespace LineageClassicHunter.Decision.Tests;

/// <summary>
/// Stuck-target detection over many decisions: progress is measured against a baseline (not tick to tick), and a target in
/// attack range whose HP is unknown is bounded only by the configurable <c>UnknownHpAttackTimeoutSeconds</c>.
/// </summary>
public sealed class TargetProgressTests
{
    private static readonly Dictionary<long, DateTimeOffset> NoneIgnored = [];

    private static TargetSelector Create(Action<DecisionSettings>? configure = null) => new(Settings(configure));

    private static TargetSelection SelectAt(TargetSelector selector, TargetLock? current, double seconds, params TrackedMonster[] monsters)
    {
        var now = T0.AddSeconds(seconds);
        var fresh = monsters.Select(m => m with { LastSeen = now }).ToArray();
        return selector.Select(new TargetSelectionContext(Player, fresh, current, NoneIgnored, now));
    }

    /// <summary>
    /// Decides every <paramref name="step"/> seconds after <paramref name="from"/> up to and including <paramref name="to"/>,
    /// asserting the target is kept every time; returns the final lock.
    /// </summary>
    private static TargetLock Engage(TargetSelector selector, TargetLock start, double from, double to, double step, Func<double, TrackedMonster> monsterAt)
    {
        var current = start;
        var ticks = (int)Math.Round((to - from) / step);
        for (var i = 1; i <= ticks; i++)
        {
            var t = Math.Round(from + (i * step), 3);
            var selection = SelectAt(selector, current, t, monsterAt(t));
            Assert.True(selection.Change == TargetChange.Kept, $"The target was not kept at {t} s: {selection.Reason}");
            current = selection.NextLock!;
        }

        return current;
    }

    private static TrackedMonster InRange(double? hp) => Monster(1, 101, 100, hp: hp);

    private static TargetLock Lock(double? hp, double distance) => new(1, T0, hp, distance, T0);

    // ---------------- Baseline progress ----------------

    [Fact]
    public void SlowSteadyApproach_AccumulatesProgress_AndIsNotAbandoned()
    {
        // 0.1 tiles per 200 ms tick: below ProgressDistance (0.5) each tick, but 0.5 tiles every second overall.
        var final = Engage(Create(), Lock(1.0, 10), 0, 12, 0.2, t => Monster(1, 110 - (t / 0.2 * 0.1), 100));

        Assert.True(final.BaselineDistance <= 4.5, $"Baseline distance {final.BaselineDistance} did not follow the approach.");
        Assert.True(final.LastProgressAt >= T0.AddSeconds(11), $"Last progress {final.LastProgressAt} is stale.");
    }

    [Fact]
    public void MovingBackAndForth_IsNotProgress_AndIsAbandoned()
    {
        var selector = Create();
        var oscillating = (double t) => Monster(1, Math.Round(t / 0.2) % 2 == 0 ? 103 : 104, 100);

        var current = Engage(selector, Lock(1.0, 3), 0, 8, 0.2, oscillating);
        var abandoned = SelectAt(selector, current, 8.2, oscillating(8.2));

        Assert.Equal(TargetChange.Lost, abandoned.Change);
        Assert.Contains("no progress for 8 s", abandoned.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void RegenerationAboveTheBaseline_IsNotProgress_OnlyNetDamageIs()
    {
        var selector = Create();
        var current = Lock(0.6, 1);

        var regenerated = SelectAt(selector, current, 3, InRange(0.8)).NextLock!;
        Assert.Equal((0.6, T0), (regenerated.BaselineHpRatio!.Value, regenerated.LastProgressAt));

        var damagedButAboveBaseline = SelectAt(selector, regenerated, 5, InRange(0.7)).NextLock!;
        Assert.Equal((0.6, T0), (damagedButAboveBaseline.BaselineHpRatio!.Value, damagedButAboveBaseline.LastProgressAt));

        var netDamage = SelectAt(selector, damagedButAboveBaseline, 7, InRange(0.55)).NextLock!;
        Assert.Equal((0.55, T0.AddSeconds(7)), (netDamage.BaselineHpRatio!.Value, netDamage.LastProgressAt));
    }

    [Fact]
    public void KnownHp_InRange_WithoutDamage_IsAbandonedAfterTheStuckTimeout()
    {
        var selector = Create(); // UnknownHpAttackTimeoutSeconds (60) does not apply: HP is known.
        var current = Engage(selector, Lock(0.5, 1), 0, 8, 0.2, _ => InRange(0.5));

        var abandoned = SelectAt(selector, current, 8.2, InRange(0.5));

        Assert.Equal(TargetChange.Lost, abandoned.Change);
        Assert.Contains("no progress for 8 s", abandoned.Reason, StringComparison.Ordinal);
    }

    // ---------------- Unknown HP in attack range ----------------

    [Fact]
    public void UnknownHp_SustainedAttack_IsKeptUntilTheConfiguredTimeout()
    {
        var selector = Create(); // Default UnknownHpAttackTimeoutSeconds = 60; the 8 s rule must not apply.

        var current = Engage(selector, Lock(null, 1), 0, 59.8, 0.2, _ => InRange(null));
        var abandoned = SelectAt(selector, current, 60.2, InRange(null));

        Assert.Equal(TargetChange.Lost, abandoned.Change);
        Assert.Contains("attacked for 60 s without evidence of damage (HP unknown)", abandoned.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownHp_TimeoutZero_NeverAbandonsAnOngoingAttack()
    {
        var selector = Create(s => s.UnknownHpAttackTimeoutSeconds = 0);

        var final = Engage(selector, Lock(null, 1), 0, 1800, 1, _ => InRange(null)); // 30 minutes.

        Assert.Equal(T0, final.LastProgressAt);
    }

    [Fact]
    public void UnknownHp_LongerEncounter_RespectsALargerConfiguredTimeout()
    {
        var selector = Create(s => s.UnknownHpAttackTimeoutSeconds = 300);

        var current = Engage(selector, Lock(null, 1), 0, 300, 1, _ => InRange(null));
        var abandoned = SelectAt(selector, current, 301, InRange(null));

        Assert.Equal(TargetChange.Lost, abandoned.Change);
    }

    [Fact]
    public void HpBecomesKnownMidFight_AndFalls_IsKeptBeyondTheUnknownHpTimeout()
    {
        var selector = Create();
        double? HpAt(double t) => t < 40 ? null : Math.Round(0.9 - (0.01 * (t - 40)), 3);

        var final = Engage(selector, Lock(null, 1), 0, 100, 1, t => InRange(HpAt(t)));

        Assert.Equal(0.3, final.BaselineHpRatio!.Value, 3);
        Assert.Equal(T0.AddSeconds(100), final.LastProgressAt);
    }

    [Fact]
    public void HpBecomesKnownAndStaysFlat_StartsTheStuckTimeoutFromThatMoment()
    {
        var selector = Create();
        TrackedMonster At(double t) => InRange(t < 40 ? null : 0.9);

        var current = Engage(selector, Lock(null, 1), 0, 48, 0.2, At);
        Assert.Equal(T0.AddSeconds(40), current.LastProgressAt);

        var abandoned = SelectAt(selector, current, 48.2, At(48.2));
        Assert.Equal(TargetChange.Lost, abandoned.Change);
        Assert.Contains("no progress for 8 s", abandoned.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void SwitchMargin_StillSwitches_DuringALongUnknownHpFight()
    {
        var selector = Create(s => s.TargetPriorities = new() { ["Dragon"] = 3 });
        var current = Engage(selector, Lock(null, 1), 0, 45, 1, _ => InRange(null));

        var switched = SelectAt(selector, current, 46, InRange(null), Monster(2, 102, 100, name: "Dragon"));

        Assert.Equal((TargetChange.Switched, 2L), (switched.Change, switched.Target!.TrackId));
    }

    [Fact]
    public void SteppingOutOfRangeBriefly_GetsAFreshApproachWindow_ButDoesNotResetTheUnknownHpTimeout()
    {
        var selector = Create();
        TrackedMonster At(double t) => t is > 30 and <= 31 ? Monster(1, 102, 100, hp: null) : InRange(null);

        // Out of range at 30.2–31 s, 30 s after the last progress: kept, because the approach window starts when it left.
        var current = Engage(selector, Lock(null, 1), 0, 59.8, 0.2, At);

        // Coming back in range is not progress: the unknown-HP timeout still counts from the start of the fight.
        Assert.Equal(T0, current.LastProgressAt);
        Assert.Equal(TargetChange.Lost, SelectAt(selector, current, 60.2, InRange(null)).Change);
    }

    [Fact]
    public void SteppingOutOfRange_AndStayingThere_IsAbandonedAfterTheStuckTimeout()
    {
        var selector = Create();
        TrackedMonster At(double t) => t <= 30 ? InRange(null) : Monster(1, 102, 100, hp: null);

        var current = Engage(selector, Lock(null, 1), 0, 38, 0.2, At);
        var abandoned = SelectAt(selector, current, 38.2, At(38.2));

        Assert.Equal(TargetChange.Lost, abandoned.Change);
        Assert.Contains("no progress for 8 s", abandoned.Reason, StringComparison.Ordinal);
    }
}

/// <summary>The full decision chain the Hunting Engine consumes, over a long encounter.</summary>
public sealed class LongEncounterDecisionTests
{
    [Fact]
    public void ThreeMinuteUnknownHpFight_WithTimeoutDisabled_KeepsAttackingTheSameTarget()
    {
        var settings = Settings(s => s.UnknownHpAttackTimeoutSeconds = 0);
        var engine = new DecisionEngine(new TargetSelector(settings), settings);
        var memory = DecisionMemory.Empty;

        for (var second = 0; second <= 180; second++)
        {
            var now = T0.AddSeconds(second);
            var monster = Monster(1, 101, 100, hp: null, lastSeen: now);
            var result = engine.Decide(new DecisionContext(State(), Tracking(monster), memory, now));

            Assert.True(result.Action == DecisionAction.Attack && result.Target?.TrackId == 1, $"At {second} s: {result.Action} ({result.Reason})");
            memory = result.NextMemory;
        }
    }

    [Fact]
    public void UnknownHpTimeout_BoundsAnUnhittableTarget_AndThenItIsIgnored()
    {
        var settings = Settings(s => s.UnknownHpAttackTimeoutSeconds = 20);
        var engine = new DecisionEngine(new TargetSelector(settings), settings);
        var memory = DecisionMemory.Empty;
        DecisionResult? result = null;

        for (var second = 0; second <= 21; second++)
        {
            var now = T0.AddSeconds(second);
            result = engine.Decide(new DecisionContext(State(), Tracking(Monster(1, 101, 100, hp: null, lastSeen: now)), memory, now));
            memory = result.NextMemory;
        }

        Assert.Equal(DecisionAction.Search, result!.Action);
        Assert.True(memory.IgnoredUntil.ContainsKey(1), "The abandoned target should be ignored for a while.");
    }
}
