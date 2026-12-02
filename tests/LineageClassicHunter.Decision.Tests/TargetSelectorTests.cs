using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Decision.Configuration;
using LineageClassicHunter.Decision.Rules;
using static LineageClassicHunter.Decision.Tests.World;

namespace LineageClassicHunter.Decision.Tests;

public sealed class DistanceEvaluatorTests
{
    [Theory]
    [InlineData(DistanceMetric.Chebyshev, 4)]
    [InlineData(DistanceMetric.Manhattan, 7)]
    [InlineData(DistanceMetric.Euclidean, 5)]
    public void Metrics(DistanceMetric metric, double expected)
    {
        Assert.Equal(expected, DistanceEvaluator.Measure(new WorldPosition(0, 0, 1), new WorldPosition(3, 4, 1), metric));
    }

    [Fact]
    public void DifferentMaps_HaveNoDistance()
    {
        Assert.Null(DistanceEvaluator.Measure(new WorldPosition(0, 0, 1), new WorldPosition(0, 0, 2), DistanceMetric.Chebyshev));
    }
}

public sealed class TargetSelectorTests
{
    private static readonly Dictionary<long, DateTimeOffset> NoneIgnored = [];

    private static TargetSelection Select(TargetSelector selector, TargetLock? current, DateTimeOffset now, IReadOnlyDictionary<long, DateTimeOffset>? ignored, params TrackedMonster[] monsters) =>
        selector.Select(new TargetSelectionContext(Player, monsters, current, ignored ?? NoneIgnored, now));

    private static TargetSelector Create(Action<DecisionSettings>? configure = null) => new(Settings(configure));

    [Fact]
    public void NoMonsters_NoTarget()
    {
        var selection = Select(Create(), null, T0, null);

        Assert.Null(selection.Target);
        Assert.Equal(TargetChange.None, selection.Change);
    }

    [Fact]
    public void Acquires_TheNearestWhenAllElseIsEqual()
    {
        var selection = Select(Create(), null, T0, null, Monster(1, 105, 100), Monster(2, 102, 101), Monster(3, 108, 108));

        Assert.Equal(2, selection.Target!.TrackId);
        Assert.Equal(2, selection.Distance); // Chebyshev.
        Assert.Equal(TargetChange.Acquired, selection.Change);
        Assert.Equal(new TargetLock(2, T0, 1.0, 2, T0), selection.NextLock);
    }

    [Fact]
    public void Priorities_OutweighDistance()
    {
        var selector = Create(s => s.TargetPriorities = new() { ["skeleton"] = 2 });

        var selection = Select(selector, null, T0, null, Monster(1, 101, 100, "Orc"), Monster(2, 108, 100, "Skeleton"));

        Assert.Equal(2, selection.Target!.TrackId); // 2×10 − 8 = 12 beats 0 − 1 = −1.
    }

    [Fact]
    public void LowHp_IsPreferred_ToFinishMonstersOff()
    {
        var selection = Select(Create(), null, T0, null, Monster(1, 102, 100, hp: 1.0), Monster(2, 103, 100, hp: 0.2));

        Assert.Equal(2, selection.Target!.TrackId); // 0.8×5 − 3 = 1 beats −2.
    }

    [Fact]
    public void Ties_AreBrokenByTrackId()
    {
        var selection = Select(Create(), null, T0, null, Monster(7, 103, 100), Monster(3, 100, 103));

        Assert.Equal(3, selection.Target!.TrackId);
    }

    [Theory]
    [InlineData("dead")]
    [InlineData("on another map")]
    [InlineData("ignored by name")]
    [InlineData("not in the allowed list")]
    [InlineData("stale track")]
    [InlineData("low detection confidence")]
    [InlineData("out of range")]
    public void Validation_RejectsIneligibleMonsters_WithAReason(string reason)
    {
        var selector = reason switch
        {
            "ignored by name" => Create(s => s.IgnoredTargets = ["Orc"]),
            "not in the allowed list" => Create(s => s.AllowedTargets = ["Skeleton"]),
            _ => Create(),
        };
        var monster = reason switch
        {
            "dead" => Monster(1, 101, 100, alive: false),
            "on another map" => Monster(1, 101, 100, map: Map + 1),
            "stale track" => Monster(1, 101, 100, lastSeen: T0.AddSeconds(-5)),
            "low detection confidence" => Monster(1, 101, 100, sources: TrackSources.Visual, confidence: 0.5),
            "out of range" => Monster(1, 150, 100),
            _ => Monster(1, 101, 100),
        };

        var selection = Select(selector, null, T0, null, monster);

        Assert.Null(selection.Target);
        Assert.Equal(reason, Assert.Single(selection.Candidates).RejectionReason);
    }

    [Fact]
    public void VisualOnlyTargets_CanBeDisabled()
    {
        var selection = Select(Create(s => s.AllowVisualOnlyTargets = false), null, T0, null, Monster(1, 101, 100, sources: TrackSources.Visual, confidence: 0.99));

        Assert.Equal("visual-only targets are disabled", Assert.Single(selection.Candidates).RejectionReason);
    }

    [Fact]
    public void EngagedTarget_IsKept_EvenIfASlightlyBetterOneAppears()
    {
        var current = new TargetLock(1, T0, 1.0, 3, T0);

        // Monster 2 scores 2 higher (distance 1 vs 3): below the switch margin of 5.
        var selection = Select(Create(), current, T0.AddSeconds(1), null, Monster(1, 103, 100), Monster(2, 101, 100));

        Assert.Equal(1, selection.Target!.TrackId);
        Assert.Equal(TargetChange.Kept, selection.Change);
    }

    [Fact]
    public void Switches_WhenAnotherTargetIsClearlyBetter()
    {
        var current = new TargetLock(1, T0, 1.0, 10, T0);

        var selection = Select(Create(), current, T0.AddSeconds(1), null, Monster(1, 110, 100), Monster(2, 101, 100, hp: 0.1));

        Assert.Equal(2, selection.Target!.TrackId);
        Assert.Equal(TargetChange.Switched, selection.Change);
        Assert.Equal(T0.AddSeconds(1), selection.NextLock!.AcquiredAt);
    }

    [Fact]
    public void EngagedTarget_UsesTheLeashRange()
    {
        var current = new TargetLock(1, T0, 1.0, 13, T0);

        // 14 tiles: beyond MaxTargetDistance (12) for new targets, within LeashDistance (16) for the engaged one.
        Assert.Equal(TargetChange.Kept, Select(Create(), current, T0.AddSeconds(1), null, Monster(1, 114, 100)).Change);
        Assert.Null(Select(Create(), null, T0, null, Monster(1, 114, 100)).Target);
    }

    [Fact]
    public void DeadTarget_IsLost_AndReplacedByTheBestRemaining()
    {
        var current = new TargetLock(1, T0, 0.1, 1, T0);

        var replaced = Select(Create(), current, T0.AddSeconds(1), null, Monster(1, 101, 100, hp: 0, alive: false), Monster(2, 104, 100));
        var lost = Select(Create(), current, T0.AddSeconds(1), null, Monster(1, 101, 100, hp: 0, alive: false));

        Assert.Equal((2L, TargetChange.Switched), (replaced.Target!.TrackId, replaced.Change));
        Assert.Contains("dead", replaced.Reason, StringComparison.Ordinal);
        Assert.Equal(TargetChange.Lost, lost.Change);
        Assert.Null(lost.NextLock);
    }

    [Fact]
    public void Progress_RefreshesTheLock()
    {
        var current = new TargetLock(1, T0, 1.0, 1, T0);

        var selection = Select(Create(), current, T0.AddSeconds(3), null, Monster(1, 101, 100, hp: 0.7, lastSeen: T0.AddSeconds(3)));

        Assert.Equal(
            new TargetLock(1, T0, 0.7, 1, T0.AddSeconds(3), LastInRangeAt: T0.AddSeconds(3), NetHpReference: 0.7, NetReferenceAt: T0.AddSeconds(3)),
            selection.NextLock);
    }

    [Fact]
    public void StuckTarget_IsAbandonedAndIgnored_ThenEligibleAgainLater()
    {
        var selector = Create(s => { s.StuckTimeoutSeconds = 8; s.IgnoreStuckTargetSeconds = 30; });
        var current = new TargetLock(1, T0, 0.5, 1, T0);
        var stuckMonster = Monster(1, 101, 100, hp: 0.5, lastSeen: T0.AddSeconds(9));
        var other = Monster(2, 105, 100, lastSeen: T0.AddSeconds(9));

        var abandoned = Select(selector, current, T0.AddSeconds(9), null, stuckMonster, other);

        Assert.Equal(2, abandoned.Target!.TrackId);
        Assert.Contains("no progress", abandoned.Reason, StringComparison.Ordinal);
        Assert.Equal(T0.AddSeconds(39), abandoned.NextIgnoredUntil[1]);

        var whileIgnored = Select(selector, null, T0.AddSeconds(20), abandoned.NextIgnoredUntil, stuckMonster with { LastSeen = T0.AddSeconds(20) });
        Assert.Equal("temporarily ignored (was stuck)", Assert.Single(whileIgnored.Candidates).RejectionReason);

        var afterwards = Select(selector, null, T0.AddSeconds(40), abandoned.NextIgnoredUntil, stuckMonster with { LastSeen = T0.AddSeconds(40) });
        Assert.Equal(1, afterwards.Target!.TrackId);
        Assert.Empty(afterwards.NextIgnoredUntil);
    }

    [Fact]
    public void ApproachingCountsAsProgress()
    {
        var current = new TargetLock(1, T0, null, 6, T0);

        var selection = Select(Create(), current, T0.AddSeconds(9), null, Monster(1, 105, 100, hp: null, lastSeen: T0.AddSeconds(9)));

        Assert.Equal(TargetChange.Kept, selection.Change);
        Assert.Equal(T0.AddSeconds(9), selection.NextLock!.LastProgressAt);
    }
}
