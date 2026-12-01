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
/// progress for <c>StuckTimeoutSeconds</c> (then it is ignored for a while), or another candidate beats it by <c>SwitchMargin</c>.</item>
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

        // Progress: HP fell, or (while approaching) the distance shrank.
        var progressed = (engaged.Monster.HpRatio is { } hp && current.LastHpRatio is { } lastHp && hp < lastHp)
            || engaged.Distance <= current.LastDistance - _settings.ProgressDistance;
        var lastProgress = progressed ? now : current.LastProgressAt;
        if ((now - lastProgress).TotalSeconds > _settings.StuckTimeoutSeconds)
        {
            ignoredUntil[current.TrackId] = now.AddSeconds(_settings.IgnoreStuckTargetSeconds);
            return Replace(current.TrackId, $"Target abandoned: no progress for {Format(_settings.StuckTimeoutSeconds)} s.");
        }

        var challenger = ranked.FirstOrDefault(c => c.Monster.TrackId != current.TrackId);
        if (challenger is not null && challenger.Score > engaged.Score + _settings.SwitchMargin)
        {
            return Result(challenger, TargetChange.Switched, $"Switched: a target scores {Format(challenger.Score - engaged.Score)} higher (margin {Format(_settings.SwitchMargin)}).");
        }

        var kept = current with { LastHpRatio = engaged.Monster.HpRatio, LastDistance = engaged.Distance, LastProgressAt = lastProgress };
        return new TargetSelection(engaged.Monster, Round(engaged.Distance), kept, TargetChange.Kept, "Keeping the engaged target.", evaluations, ignoredUntil);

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
