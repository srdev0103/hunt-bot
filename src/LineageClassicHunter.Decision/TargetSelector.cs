using System.Globalization;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Decision.Configuration;
using LineageClassicHunter.Decision.Rules;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Decision;

/// <summary>
/// Default <see cref="ITargetSelector"/>.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item><b>Validation</b>: a monster is a candidate only if it is alive, on the player's map, recently confirmed,
/// within range, allowed by the name lists, not temporarily ignored, and (if visual-only) confident enough.</item>
/// <item><b>Priority score</b>: <c>priority × PriorityWeight + (1 − HP) × LowHpWeight − distance × DistanceWeight</c>;
/// ties are broken by distance, then track ID, so the choice is deterministic.</item>
/// <item><b>Switching</b>: an engaged target is kept (with the larger leash range) unless it becomes invalid, makes no
/// progress against its baseline for <c>StuckTimeoutSeconds</c> (or, within attack range with HP unknown, for
/// <c>UnknownHpAttackTimeoutSeconds</c>; then it is ignored for a while), or another candidate beats it by <c>SwitchMargin</c>.</item>
/// </list>
/// </remarks>
internal sealed class TargetSelector : ITargetSelector
{
    private readonly DecisionSettings _settings;
    private readonly Dictionary<string, int> _priorities;
    private readonly HashSet<string> _allowed;
    private readonly HashSet<string> _ignored;

    public TargetSelector(IOptions<DecisionSettings> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings.Value;
        _priorities = new Dictionary<string, int>(_settings.TargetPriorities, StringComparer.OrdinalIgnoreCase);
        _allowed = new HashSet<string>(_settings.AllowedTargets, StringComparer.OrdinalIgnoreCase);
        _ignored = new HashSet<string>(_settings.IgnoredTargets, StringComparer.OrdinalIgnoreCase);
    }

    public TargetSelection Select(TargetSelectionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var now = context.Now;
        var ignoredUntil = context.IgnoredUntil.Where(kv => kv.Value > now).ToDictionary(kv => kv.Key, kv => kv.Value);
        var current = context.CurrentTarget;

        // Evaluate every monster (the engaged one with the leash range).
        var evaluations = new List<CandidateEvaluation>();
        var eligible = new List<Candidate>();
        foreach (var monster in context.Monsters.OrderBy(m => m.TrackId))
        {
            var isCurrent = monster.TrackId == current?.TrackId;
            var distance = DistanceEvaluator.Measure(context.PlayerPosition, monster.Position, _settings.DistanceMetric);
            var rejection = Validate(monster, distance, isCurrent, ignoredUntil, now);
            if (rejection is not null)
            {
                evaluations.Add(new CandidateEvaluation(monster.TrackId, monster.Name, Round(distance), null, false, rejection));
                continue;
            }

            var score = Score(monster, distance!.Value);
            eligible.Add(new Candidate(monster, distance.Value, score));
            evaluations.Add(new CandidateEvaluation(monster.TrackId, monster.Name, Round(distance), Round(score), true, null));
        }

        var ranked = eligible.OrderByDescending(c => c.Score).ThenBy(c => c.Distance).ThenBy(c => c.Monster.TrackId).ToList();

        if (current is null)
        {
            return ranked.Count == 0
                ? Result(null, TargetChange.None, "No eligible target.")
                : Result(ranked[0], TargetChange.Acquired, $"Acquired the best-scoring target ({Format(ranked[0].Score)}).");
        }

        var engaged = ranked.FirstOrDefault(c => c.Monster.TrackId == current.TrackId);
        if (engaged is null)
        {
            var why = evaluations.FirstOrDefault(e => e.TrackId == current.TrackId)?.RejectionReason ?? "no longer tracked";
            return Replace(current.TrackId, $"Target lost ({why}).");
        }

        var progress = EvaluateProgress(current, engaged, now);
        if (progress.TimeoutSeconds is { } timeout && (now - progress.ClockStart).TotalSeconds > timeout)
        {
            ignoredUntil[current.TrackId] = now.AddSeconds(_settings.IgnoreStuckTargetSeconds);
            return Replace(
                current.TrackId,
                progress.Kind switch
                {
                    StuckKind.HpUnknownInRange => $"Target abandoned: attacked for {Format(timeout)} s without evidence of damage (HP unknown).",
                    StuckKind.NoNetDamage => $"Target abandoned: no net damage for {Format(timeout)} s (it regenerates as fast as it is hit).",
                    _ => $"Target abandoned: no progress for {Format(timeout)} s.",
                });
        }

        var challenger = ranked.FirstOrDefault(c => c.Monster.TrackId != current.TrackId);
        if (challenger is not null && challenger.Score > engaged.Score + _settings.SwitchMargin)
        {
            return Result(challenger, TargetChange.Switched, $"Switched: a target scores {Format(challenger.Score - engaged.Score)} higher (margin {Format(_settings.SwitchMargin)}).");
        }

        return new TargetSelection(engaged.Monster, Round(engaged.Distance), progress.Lock, TargetChange.Kept, "Keeping the engaged target.", evaluations, ignoredUntil);

        TargetSelection Replace(long previousTrackId, string reason)
        {
            var next = ranked.FirstOrDefault(c => c.Monster.TrackId != previousTrackId);
            return next is null
                ? Result(null, TargetChange.Lost, reason)
                : Result(next, TargetChange.Switched, reason + " Switched to the best remaining target.");
        }

        TargetSelection Result(Candidate? candidate, TargetChange change, string reason) =>
            new(
                candidate?.Monster,
                candidate is null ? null : Round(candidate.Distance),
                candidate is null ? null : new TargetLock(candidate.Monster.TrackId, now, candidate.Monster.HpRatio, candidate.Distance, now),
                change,
                reason,
                evaluations,
                ignoredUntil);
    }

    private string? Validate(TrackedMonster monster, double? distance, bool isCurrent, Dictionary<long, DateTimeOffset> ignoredUntil, DateTimeOffset now)
    {
        if (!monster.IsAlive)
        {
            return "dead";
        }

        if (distance is null)
        {
            return "on another map";
        }

        if (monster.Name is { } name && _ignored.Contains(name))
        {
            return "ignored by name";
        }

        if (_allowed.Count > 0 && (monster.Name is null || !_allowed.Contains(monster.Name)))
        {
            return "not in the allowed list";
        }

        if (ignoredUntil.ContainsKey(monster.TrackId))
        {
            return "temporarily ignored (was stuck)";
        }

        if ((now - monster.LastSeen).TotalSeconds > _settings.MaxTrackAgeSeconds)
        {
            return "stale track";
        }

        var visualOnly = !monster.Sources.HasFlag(TrackSources.GameState);
        if (visualOnly && !_settings.AllowVisualOnlyTargets)
        {
            return "visual-only targets are disabled";
        }

        if (visualOnly && monster.Confidence < _settings.MinVisualConfidence)
        {
            return "low detection confidence";
        }

        var range = isCurrent ? _settings.LeashDistance : _settings.MaxTargetDistance;
        return distance > range ? "out of range" : null;
    }

    /// <summary>
    /// Compares the engaged target with its baseline (HP and distance at the last progress) and returns the updated lock
    /// and the stuck timeout that applies now (<c>null</c> = no timeout).
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Progress = HP fell at least <c>ProgressHpRatio</c> below the baseline HP, or the distance shrank to at most
    /// baseline − <c>ProgressDistance</c>. The distance baseline moves only on progress, so steady approaches accumulate and
    /// back-and-forth movement does not count. The HP baseline also follows regeneration upward (without restarting the
    /// clock), so a target that healed is not abandoned merely because it has not yet fallen below its earlier lowest HP.</item>
    /// <item>Within attack range with HP known, a second clock requires <b>net</b> damage: HP must fall
    /// <c>ProgressHpRatio</c> below the HP at the last net damage within <c>NetProgressTimeoutSeconds</c> (0 = off), so a
    /// target that regenerates as fast as it is hit is still abandoned. Leaving the range clears this reference.</item>
    /// <item>The first time the target's HP becomes known, it becomes the HP baseline and restarts the clock: from then on
    /// damage can be measured. The HP baseline is kept if HP becomes unknown again, so this can happen once per lock.</item>
    /// <item>Within attack range with HP unknown there is no evidence of damage: <c>UnknownHpAttackTimeoutSeconds</c>
    /// applies (0 = never abandon) instead of <c>StuckTimeoutSeconds</c>.</item>
    /// <item>Out of attack range, the approach is measured from the later of the last progress and the last time the
    /// target was in range, so a monster stepping back during a long fight gets a fresh <c>StuckTimeoutSeconds</c> window.
    /// A target bouncing in and out of range stays bounded by the in-range timeout, which this does not reset.</item>
    /// </list>
    /// </remarks>
    private Progress EvaluateProgress(TargetLock current, Candidate engaged, DateTimeOffset now)
    {
        var hp = engaged.Monster.HpRatio;
        var distance = engaged.Distance;
        var inRange = distance <= _settings.AttackRange;

        var hpFell = hp is { } h && current.BaselineHpRatio is { } baseHp && IsDamage(baseHp, h);
        var hpRose = hp is { } r && current.BaselineHpRatio is { } lowHp && r > lowHp;
        var closer = distance <= current.BaselineDistance - _settings.ProgressDistance;
        var hpFirstKnown = hp is not null && current.BaselineHpRatio is null;

        var next = hpFell || closer
            ? current with { BaselineHpRatio = hp ?? current.BaselineHpRatio, BaselineDistance = distance, LastProgressAt = now }
            : hpFirstKnown
                ? current with { BaselineHpRatio = hp, LastProgressAt = now }
                : hpRose
                    ? current with { BaselineHpRatio = hp } // Regeneration: follow it up, but it is not progress.
                    : current;

        if (!inRange)
        {
            next = next with { NetHpReference = null, NetReferenceAt = null };
            var since = current.LastInRangeAt is { } left && left > next.LastProgressAt ? left : next.LastProgressAt;
            return new Progress(next, since, _settings.StuckTimeoutSeconds, StuckKind.NoProgress);
        }

        next = next with { LastInRangeAt = now };
        if (hp is not { } known)
        {
            double? unknownHpTimeout = _settings.UnknownHpAttackTimeoutSeconds > 0 ? _settings.UnknownHpAttackTimeoutSeconds : null;
            return new Progress(next, next.LastProgressAt, unknownHpTimeout, StuckKind.HpUnknownInRange);
        }

        if (next.NetHpReference is not { } reference || next.NetReferenceAt is null || IsDamage(reference, known))
        {
            next = next with { NetHpReference = known, NetReferenceAt = now };
        }

        var noProgress = new Progress(next, next.LastProgressAt, _settings.StuckTimeoutSeconds, StuckKind.NoProgress);
        if (_settings.NetProgressTimeoutSeconds <= 0 || next.NetReferenceAt is not { } netSince)
        {
            return noProgress;
        }

        // Both clocks apply; report the one that runs out first.
        var netDeadline = netSince.AddSeconds(_settings.NetProgressTimeoutSeconds);
        return netDeadline < next.LastProgressAt.AddSeconds(_settings.StuckTimeoutSeconds)
            ? new Progress(next, netSince, _settings.NetProgressTimeoutSeconds, StuckKind.NoNetDamage)
            : noProgress;
    }

    /// <summary>Absorbs floating-point error in HP differences (0.30 - 0.28 is slightly below 0.02).</summary>
    private const double HpTolerance = 1e-9;

    /// <summary>Whether HP fell from <paramref name="from"/> to <paramref name="to"/> by at least <c>ProgressHpRatio</c>.</summary>
    private bool IsDamage(double from, double to) => to < from && from - to >= _settings.ProgressHpRatio - HpTolerance;

    /// <summary>Which stuck rule a <see cref="Progress"/> clock belongs to (for the abandonment reason).</summary>
    private enum StuckKind
    {
        NoProgress,
        HpUnknownInRange,
        NoNetDamage,
    }

    /// <summary>Result of <see cref="EvaluateProgress"/>: the updated lock and when the stuck clock started (null timeout = none).</summary>
    private sealed record Progress(TargetLock Lock, DateTimeOffset ClockStart, double? TimeoutSeconds, StuckKind Kind);

    private double Score(TrackedMonster monster, double distance)
    {
        var priority = monster.Name is { } name && _priorities.TryGetValue(name, out var p) ? p : 0;
        var missingHp = 1 - (monster.HpRatio ?? 1);
        return (priority * _settings.PriorityWeight) + (missingHp * _settings.LowHpWeight) - (distance * _settings.DistanceWeight);
    }

    private static double? Round(double? value) => value is { } v ? Math.Round(v, 3) : null;

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private sealed record Candidate(TrackedMonster Monster, double Distance, double Score);
}
