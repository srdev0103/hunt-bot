using System.Globalization;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Decision.Configuration;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Decision;

/// <summary>
/// Default <see cref="IDecisionEngine"/>: prioritised rules, first match wins.
/// </summary>
/// <remarks>
/// <code>
/// 1. No usable game state / player position          → Wait
/// 2. Player dead                                      → Wait
/// 3. HP ≤ HealHpRatio and healing cooldown elapsed    → UseHealing   (even in combat)
/// 4. Not engaged and HP/MP low (or still resting)     → Rest         (no new target while resting)
/// 5. Target selected, within AttackRange              → Attack
/// 6. Target selected, farther away                    → Approach
/// 7. Otherwise                                        → Search
/// </code>
/// </remarks>
internal sealed class DecisionEngine : IDecisionEngine
{
    private readonly ITargetSelector _targetSelector;
    private readonly DecisionSettings _settings;

    public DecisionEngine(ITargetSelector targetSelector, IOptions<DecisionSettings> settings)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(settings);
        _targetSelector = targetSelector;
        _settings = settings.Value;
    }

    public DecisionResult Decide(DecisionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var memory = context.Memory;
        var player = context.State.Player;
        var now = context.Now;

        if (context.State.Status == GameStateStatus.Unavailable || player.Position is not { } position)
        {
            return Idle(memory, context.State.Status == GameStateStatus.Unavailable ? "Game state is unavailable." : "Player position is unknown.");
        }

        if (player.IsAlive == false)
        {
            return Idle(memory with { IsResting = false }, "The player is dead.");
        }

        var selection = _targetSelector.Select(new TargetSelectionContext(position, context.Tracking.Monsters, memory.Target, memory.IgnoredUntil, now));
        var baseMemory = memory with { IgnoredUntil = selection.NextIgnoredUntil };
        var hp = player.HpRatio;
        var mp = player.MpRatio;

        // Rule 3: healing has top priority while alive, including during a fight.
        if (hp is { } hpNow && hpNow <= _settings.HealHpRatio
            && (memory.LastHealingAt is not { } lastHeal || (now - lastHeal).TotalSeconds >= _settings.HealingCooldownSeconds))
        {
            return Result(
                DecisionAction.UseHealing,
                selection,
                $"HP {Percent(hpNow)} is at or below the healing threshold {Percent(_settings.HealHpRatio)}.",
                baseMemory with { Target = selection.NextLock, LastHealingAt = now });
        }

        // Rule 4: rest only when not engaged in a fight.
        var engaged = memory.Target is not null && selection.Change == TargetChange.Kept;
        var restReason = RestReason(hp, mp, memory.IsResting);
        if (!engaged && restReason is not null)
        {
            return new DecisionResult(
                DecisionAction.Rest, null, null, memory.Target is null ? TargetChange.None : TargetChange.Lost,
                restReason, selection.Candidates, baseMemory with { Target = null, IsResting = true });
        }

        var next = baseMemory with { Target = selection.NextLock, IsResting = false };
        if (selection.Target is null)
        {
            return Result(DecisionAction.Search, selection, selection.Reason, next);
        }

        // Rules 5–6.
        return selection.Distance <= _settings.AttackRange
            ? Result(DecisionAction.Attack, selection, $"Target in attack range. {selection.Reason}", next)
            : Result(DecisionAction.Approach, selection, $"Target out of attack range. {selection.Reason}", next);
    }

    private string? RestReason(double? hp, double? mp, bool resting)
    {
        if (hp is { } h && h < _settings.RestHpRatio)
        {
            return $"HP {Percent(h)} is below the rest threshold {Percent(_settings.RestHpRatio)}.";
        }

        if (mp is { } m && m < _settings.RestMpRatio)
        {
            return $"MP {Percent(m)} is below the rest threshold {Percent(_settings.RestMpRatio)}.";
        }

        if (resting && hp is { } r && r < _settings.RestUntilHpRatio)
        {
            return $"Resting until HP reaches {Percent(_settings.RestUntilHpRatio)} (now {Percent(r)}).";
        }

        return null;
    }

    private static DecisionResult Idle(DecisionMemory memory, string reason) =>
        new(DecisionAction.Wait, null, null, memory.Target is null ? TargetChange.None : TargetChange.Lost, reason, [], memory with { Target = null });

    private static DecisionResult Result(DecisionAction action, TargetSelection selection, string reason, DecisionMemory next) =>
        new(action, selection.Target, selection.Distance, selection.Change, reason, selection.Candidates, next);

    private static string Percent(double ratio) => ratio.ToString("0%", CultureInfo.InvariantCulture);
}
