using LineageClassicHunter.Abstractions.GameState;

namespace LineageClassicHunter.GameStateProvider.Processing;

/// <summary>
/// Deterministically merges provider contributions. For every value, the available contribution with the
/// highest priority that supplies a non-null value wins (ties broken by provider name).
/// </summary>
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
        var players = ordered.Select(c => c.Player).OfType<PlayerState>().ToArray();

        var player = new PlayerState
        {
            Name = players.Select(p => p.Name).FirstOrDefault(v => v is not null),
            Level = players.Select(p => p.Level).FirstOrDefault(v => v is not null),
            Hp = players.Select(p => p.Hp).FirstOrDefault(v => v is not null),
            MaxHp = players.Select(p => p.MaxHp).FirstOrDefault(v => v is not null),
            Mp = players.Select(p => p.Mp).FirstOrDefault(v => v is not null),
            MaxMp = players.Select(p => p.MaxMp).FirstOrDefault(v => v is not null),
            Position = players.Select(p => p.Position).FirstOrDefault(v => v is not null),
        };

        var monsters = ordered.Select(c => c.Monsters).FirstOrDefault(m => m is not null) ?? [];

        // Issues from every provider, available or not, so problems stay visible.
        var issues = inputs.SelectMany(i => i.Contribution.Issues).ToList();

        var providers = inputs
            .OrderByDescending(i => i.Priority)
            .ThenBy(i => i.Contribution.ProviderName, StringComparer.Ordinal)
            .Select(i => new ProviderStatus(i.Contribution.ProviderName, i.Contribution.Kind, i.Contribution.IsAvailable, i.Contribution.Detail))
            .ToArray();

        return new MergedState(client, player, monsters, issues, providers, AnyAvailable: ordered.Length > 0);
    }

    internal sealed record MergedState(
        ClientState Client,
        PlayerState Player,
        IReadOnlyList<MonsterState> Monsters,
        List<StateValidationIssue> Issues,
        IReadOnlyList<ProviderStatus> Providers,
        bool AnyAvailable);
}
