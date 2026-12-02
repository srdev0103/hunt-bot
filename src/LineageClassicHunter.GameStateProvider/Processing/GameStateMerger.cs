using LineageClassicHunter.Abstractions.GameState;

namespace LineageClassicHunter.GameStateProvider.Processing;

/// <summary>
/// Deterministically merges provider contributions. For every value, the available contribution with the
/// highest priority that supplies a non-null value wins (ties broken by provider name).
/// </summary>
/// <remarks>
/// <b>Pairs</b> (D62): HP and MaxHp, and MP and MaxMp, are each taken together from one provider, the highest-priority one
/// that supplies a complete, plausible pair (maximum &gt; 0, value ≥ 0). Mixing them (e.g. memory HP with a screen
/// percentage's maximum of 100) would give a meaningless ratio. A higher-priority provider whose pair is incomplete or
/// implausible is skipped with a warning. If no provider has a complete pair, the highest-priority one that supplies any
/// part is used as is (validation then reports what is wrong).
/// </remarks>
internal static class GameStateMerger
{
    public static MergedState Merge(IReadOnlyList<(GameStateContribution Contribution, int Priority)> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        var ordered = inputs
            .Where(i => i.Contribution.IsAvailable)
            .OrderByDescending(i => i.Priority)
            .ThenBy(i => i.Contribution.ProviderName, StringComparer.Ordinal)
            .Select(i => i.Contribution)
            .ToArray();

        var client = ordered.Select(c => c.Client).FirstOrDefault(c => c is not null) ?? ClientState.NotRunning;
        var players = ordered.Where(c => c.Player is not null).Select(c => (Source: c, Player: c.Player!)).ToArray();
        var issues = new List<StateValidationIssue>();

        var hp = Pair(players, p => p.Hp, p => p.MaxHp, "Player.Hp", issues);
        var mp = Pair(players, p => p.Mp, p => p.MaxMp, "Player.Mp", issues);
        var position = players.FirstOrDefault(p => p.Player.Position is not null);

        var player = new PlayerState
        {
            Name = players.Select(p => p.Player.Name).FirstOrDefault(v => v is not null),
            Level = players.Select(p => p.Player.Level).FirstOrDefault(v => v is not null),
            Hp = hp.Value,
            MaxHp = hp.Max,
            Mp = mp.Value,
            MaxMp = mp.Max,
            Position = position.Player?.Position,
        };
        var sources = new PlayerValueSources(hp.Source, mp.Source, position.Source?.Kind);

        var monsters = ordered.Select(c => c.Monsters).FirstOrDefault(m => m is not null) ?? [];

        // Issues from every provider, available or not, so problems stay visible; then the merge's own.
        issues.InsertRange(0, inputs.SelectMany(i => i.Contribution.Issues));

        var providers = inputs
            .OrderByDescending(i => i.Priority)
            .ThenBy(i => i.Contribution.ProviderName, StringComparer.Ordinal)
            .Select(i => new ProviderStatus(i.Contribution.ProviderName, i.Contribution.Kind, i.Contribution.IsAvailable, i.Contribution.Detail))
            .ToArray();

        return new MergedState(client, player, monsters, issues, providers, AnyAvailable: ordered.Length > 0) { Sources = sources };
    }

    /// <summary>The value and maximum from one provider (see the remarks), and that provider's kind.</summary>
    private static (int? Value, int? Max, GameDataSourceKind? Source) Pair(
        (GameStateContribution Source, PlayerState Player)[] players,
        Func<PlayerState, int?> value,
        Func<PlayerState, int?> max,
        string subject,
        List<StateValidationIssue> issues)
    {
        var supplying = players.Where(p => value(p.Player) is not null || max(p.Player) is not null).ToArray();
        if (supplying.Length == 0)
        {
            return (null, null, null);
        }

        foreach (var (source, player) in supplying)
        {
            if (value(player) is { } v && max(player) is { } m && m > 0 && v >= 0)
            {
                foreach (var skipped in supplying.TakeWhile(p => !ReferenceEquals(p.Source, source)))
                {
                    issues.Add(new StateValidationIssue(
                        ValidationSeverity.Warning,
                        subject,
                        $"{skipped.Source.ProviderName} supplies an incomplete or implausible {subject} pair ({Show(value(skipped.Player))}/{Show(max(skipped.Player))}); using {source.ProviderName}."));
                }

                return (v, m, source.Kind);
            }
        }

        // No complete, plausible pair anywhere: keep the highest-priority provider's values as they are.
        var first = supplying[0];
        return (value(first.Player), max(first.Player), first.Source.Kind);
    }

    private static string Show(int? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-";

    internal sealed record MergedState(
        ClientState Client,
        PlayerState Player,
        IReadOnlyList<MonsterState> Monsters,
        List<StateValidationIssue> Issues,
        IReadOnlyList<ProviderStatus> Providers,
        bool AnyAvailable)
    {
        /// <summary>Which kind of provider supplied HP, MP and position.</summary>
        public PlayerValueSources Sources { get; init; } = PlayerValueSources.None;
    }
}
