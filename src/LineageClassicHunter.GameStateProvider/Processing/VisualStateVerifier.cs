using System.Globalization;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.GameStateProvider.Configuration;

namespace LineageClassicHunter.GameStateProvider.Processing;

/// <summary>
/// Visual state verification (spec 2.1.D, correction C8): compares memory data with the screen's.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Independent sources only.</b> It receives the providers' own contributions <i>before</i> the merge and never
/// sees the merged or validated state, so it cannot compare the screen with a value the screen itself supplied.</item>
/// <item>Per kind (memory, screen analysis) the highest-priority available contribution with a complete, plausible pair
/// (maximum &gt; 0, value ≥ 0) is used; otherwise that fact is NotPossible. Facts: HP ratio, MP ratio (within
/// <see cref="VisualVerificationSettings.RatioTolerance"/>) and alive (HP &gt; 0 on both sides).</item>
/// <item><b>Debounced</b>: a disagreement becomes a Mismatch only after
/// <see cref="VisualVerificationSettings.ConsecutiveMismatches"/> consecutive disagreeing refreshes (a bar animates
/// behind a value change); until then the fact keeps its previous status. Agreement or NotPossible resets the count.</item>
/// <item>A Mismatch adds a Warning issue (the state can still be Ready): it usually means a memory offset is wrong.</item>
/// </list>
/// Stateful (the counts); used by the Game State Provider under its lock.
/// </remarks>
internal sealed class VisualStateVerifier(VisualVerificationSettings settings)
{
    private const string HpFact = "Player.Hp";
    private const string MpFact = "Player.Mp";
    private const string AliveFact = "Player.Alive";

    private readonly Dictionary<string, int> _disagreements = new(StringComparer.Ordinal);
    private VisualVerification _last = VisualVerification.NotPossible;

    /// <summary>Verifies the raw contributions of one refresh; adds a warning per mismatching fact to <paramref name="issues"/>.</summary>
    public VisualVerification Verify(IReadOnlyList<(GameStateContribution Contribution, int Priority)> contributions, List<StateValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(contributions);
        ArgumentNullException.ThrowIfNull(issues);

        var hp = Compare(HpFact, contributions, p => p.Hp, p => p.MaxHp, _last.Hp, issues);
        var mp = Compare(MpFact, contributions, p => p.Mp, p => p.MaxMp, _last.Mp, issues);
        var alive = CompareAlive(contributions, issues);
        _last = new VisualVerification(hp, mp, alive);
        return _last;
    }

    private FactVerification Compare(
        string fact,
        IReadOnlyList<(GameStateContribution Contribution, int Priority)> contributions,
        Func<PlayerState, int?> value,
        Func<PlayerState, int?> max,
        FactVerification previous,
        List<StateValidationIssue> issues)
    {
        var memory = Ratio(contributions, GameDataSourceKind.Memory, value, max);
        var screen = Ratio(contributions, GameDataSourceKind.ScreenAnalysis, value, max);
        if (memory is not { } m || screen is not { } s)
        {
            return Reset(fact, memory is null ? "no memory value" : "no screen value");
        }

        var detail = string.Create(CultureInfo.InvariantCulture, $"memory {m:0%} vs screen {s:0%}");
        if (Math.Abs(m - s) <= settings.RatioTolerance + 1e-9)
        {
            _disagreements[fact] = 0;
            return new FactVerification(VerificationStatus.Verified, detail);
        }

        return Disagree(fact, detail, previous, issues,
            string.Create(CultureInfo.InvariantCulture, $"Visual verification: {detail} (tolerance {settings.RatioTolerance:0%}); check the {fact} offset."));
    }

    private FactVerification CompareAlive(IReadOnlyList<(GameStateContribution Contribution, int Priority)> contributions, List<StateValidationIssue> issues)
    {
        var memory = Ratio(contributions, GameDataSourceKind.Memory, p => p.Hp, p => p.MaxHp);
        var screen = Ratio(contributions, GameDataSourceKind.ScreenAnalysis, p => p.Hp, p => p.MaxHp);
        if (memory is not { } m || screen is not { } s)
        {
            return Reset(AliveFact, memory is null ? "no memory value" : "no screen value");
        }

        string State(double ratio) => ratio > 0 ? "alive" : "dead";
        var detail = $"memory {State(m)} vs screen {State(s)}";
        if (m > 0 == s > 0)
        {
            _disagreements[AliveFact] = 0;
            return new FactVerification(VerificationStatus.Verified, detail);
        }

        return Disagree(AliveFact, detail, _last.Alive, issues, $"Visual verification: {detail}.");
    }

    private FactVerification Disagree(string fact, string detail, FactVerification previous, List<StateValidationIssue> issues, string warning)
    {
        var count = _disagreements.GetValueOrDefault(fact) + 1;
        _disagreements[fact] = count;
        if (count < settings.ConsecutiveMismatches)
        {
            return previous; // Not persistent yet: keep the previous status.
        }

        issues.Add(new StateValidationIssue(ValidationSeverity.Warning, "Verification." + fact, warning));
        return new FactVerification(VerificationStatus.Mismatch, detail);
    }

    private FactVerification Reset(string fact, string reason)
    {
        _disagreements[fact] = 0;
        return new FactVerification(VerificationStatus.NotPossible, reason);
    }

    /// <summary>The value/max ratio from the highest-priority available contribution of <paramref name="kind"/> with a plausible pair.</summary>
    private static double? Ratio(
        IReadOnlyList<(GameStateContribution Contribution, int Priority)> contributions,
        GameDataSourceKind kind,
        Func<PlayerState, int?> value,
        Func<PlayerState, int?> max)
    {
        foreach (var (contribution, _) in contributions.Where(c => c.Contribution.IsAvailable && c.Contribution.Kind == kind).OrderByDescending(c => c.Priority))
        {
            if (contribution.Player is { } player && value(player) is { } v && max(player) is { } m && m > 0 && v >= 0)
            {
                return Math.Min(1, (double)v / m);
            }
        }

        return null;
    }
}
