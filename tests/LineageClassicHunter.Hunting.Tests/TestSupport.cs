using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Tracking;

using GameStateModel = LineageClassicHunter.Abstractions.GameState.GameState;

namespace LineageClassicHunter.Hunting.Tests;

internal sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(double seconds) => _now = _now.AddSeconds(seconds);
}

internal sealed class FakeGameState : IGameStateProvider
{
    public GameStateModel Current { get; set; } = Ready();

    public event EventHandler<GameStateChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public static GameStateModel Ready(int hp = 1000) => GameStateModel.Initial with
    {
        Sequence = 1,
        Status = GameStateStatus.Ready,
        Player = new PlayerState { Hp = hp, MaxHp = 1000, Position = new WorldPosition(0, 0) },
    };

    public static GameStateModel Unavailable() => GameStateModel.Initial with { Sequence = 1 };

    public GameStateModel Refresh() => Current;
}

internal sealed class FakeTracker : IMonsterTracker
{
    public TrackingSnapshot Current { get; set; } = TrackingSnapshot.Initial;

    public event EventHandler<TrackingChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public void Set(params TrackedMonster[] monsters) => Current = new TrackingSnapshot(Current.Sequence + 1, DateTimeOffset.UnixEpoch, monsters);

    public TrackingSnapshot Update() => Current;
}

/// <summary>Scripted decision engine: returns <see cref="Next"/>, carrying the target into the memory like the real one.</summary>
internal sealed class ScriptedDecisionEngine : IDecisionEngine
{
    public Func<DecisionContext, DecisionResult>? Next { get; set; }

    public int Calls { get; private set; }

    public Exception? Throw { get; set; }

    public DecisionResult Decide(DecisionContext context)
    {
        Calls++;
        if (Throw is not null)
        {
            throw Throw;
        }

        return Next?.Invoke(context) ?? Result(context, DecisionAction.Search);
    }

    public void Always(DecisionAction action, TrackedMonster? target = null, string reason = "scripted") =>
        Next = context => Result(context, action, target, reason);

    public static DecisionResult Result(DecisionContext context, DecisionAction action, TrackedMonster? target = null, string reason = "scripted")
    {
        var previous = context.Memory.Target;
        var change = target is null
            ? previous is null ? TargetChange.None : TargetChange.Lost
            : previous is null ? TargetChange.Acquired
            : previous.TrackId == target.TrackId ? TargetChange.Kept : TargetChange.Switched;
        var lockState = target is null ? null : new TargetLock(target.TrackId, context.Now, target.HpRatio, 1, context.Now);
        return new DecisionResult(action, target, target is null ? null : 1, change, reason, [], context.Memory with { Target = lockState });
    }
}

internal static class Monsters
{
    /// <summary>An orc next to the player; <paramref name="hp"/> overrides the HP ratio (default: 1 alive, 0 dead); <paramref name="hpUnknown"/> hides it.</summary>
    public static TrackedMonster Orc(long id = 1, bool alive = true, double? hp = null, bool hpUnknown = false) =>
        new(id, id + 100, "Orc", new WorldPosition(1, 0), WorldVelocity.Zero, hpUnknown ? null : hp ?? (alive ? 1.0 : 0), alive, TrackSources.GameState, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 0, 1);
}
