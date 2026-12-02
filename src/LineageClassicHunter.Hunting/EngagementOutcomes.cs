using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Tracking;

namespace LineageClassicHunter.Hunting;

/// <summary>How an engagement with the target ended, as far as the evidence shows.</summary>
internal enum EngagementOutcome
{
    /// <summary>The target is still tracked and alive (or there is no target): nothing ended.</summary>
    None = 0,

    /// <summary>Seen dead (or with HP 0) while being attacked.</summary>
    ConfirmedKill,

    /// <summary>Vanished while being attacked, with the game state available and no contrary HP evidence.</summary>
    ProbableKill,

    /// <summary>Disappeared (or died while not being attacked) without sufficient evidence of a kill.</summary>
    Lost,
}

/// <summary>
/// Classifies the end of an engagement from evidence only. Pure and deterministic.
/// </summary>
/// <remarks>
/// <code>
/// target still tracked, alive                          → None
/// target still tracked, alive, game state unavailable  → Lost             (the engagement is dropped: no game data)
/// target seen dead / HP 0          while Attacking     → ConfirmedKill    (otherwise Lost: not our kill)
/// target vanished, last seen HP 0  while Attacking     → ConfirmedKill
/// target vanished                  while not Attacking → Lost
/// target vanished, game state unavailable now or on the previous tick
///                                                      → Lost             (the tracker drops memory tracks then)
/// target vanished, last known HP above the threshold   → Lost             (e.g. it walked out of the object list)
/// target vanished otherwise                            → ProbableKill     (many clients remove dead monsters at once)
/// </code>
/// </remarks>
internal static class EngagementOutcomes
{
    public static EngagementOutcome Classify(
        HuntingState state,
        long? engagedTrackId,
        TrackingSnapshot tracking,
        TrackedMonster? lastSeen,
        bool gameStateAvailableNow,
        bool gameStateAvailableLastTick,
        double vanishedKillMaxHpRatio)
    {
        ArgumentNullException.ThrowIfNull(tracking);

        if (engagedTrackId is not { } id)
        {
            return EngagementOutcome.None;
        }

        var attacking = state == HuntingState.Attacking;
        var target = tracking.Monsters.FirstOrDefault(m => m.TrackId == id);
        if (target is not null)
        {
            if (IsDead(target))
            {
                return attacking ? EngagementOutcome.ConfirmedKill : EngagementOutcome.Lost;
            }

            // Without game data the engagement is dropped (the decision engine waits and clears its target). The tracker
            // removes the target a moment later, possibly after this tick, so this is where the loss is counted.
            return gameStateAvailableNow ? EngagementOutcome.None : EngagementOutcome.Lost;
        }

        var seen = lastSeen?.TrackId == id ? lastSeen : null;
        if (!attacking)
        {
            return EngagementOutcome.Lost;
        }

        if (seen is not null && IsDead(seen))
        {
            return EngagementOutcome.ConfirmedKill;
        }

        if (!gameStateAvailableNow || !gameStateAvailableLastTick)
        {
            return EngagementOutcome.Lost;
        }

        return seen?.HpRatio is { } hp && hp > vanishedKillMaxHpRatio
            ? EngagementOutcome.Lost
            : EngagementOutcome.ProbableKill;
    }

    private static bool IsDead(TrackedMonster monster) => !monster.IsAlive || monster.HpRatio is <= 0;
}
