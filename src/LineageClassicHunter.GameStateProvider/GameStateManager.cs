using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.GameStateProvider.Configuration;
using LineageClassicHunter.GameStateProvider.Processing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using GameStateModel = LineageClassicHunter.Abstractions.GameState.GameState;

namespace LineageClassicHunter.GameStateProvider;

/// <summary>
/// Default <see cref="IGameStateProvider"/>: the single owner of the game state.
/// Each refresh collects every provider (isolating failures), merges, validates, and publishes a new immutable
/// state only when its content changed.
/// </summary>
internal sealed partial class GameStateManager : IGameStateProvider
{
    private readonly IReadOnlyList<IGameStateDataProvider> _providers;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<GameStateManager> _logger;
    private readonly Lock _sync = new();
    private readonly HashSet<string> _failingProviders = new(StringComparer.Ordinal);
    private readonly VisualStateVerifier _verifier;
    private readonly bool _playerRelativeWhenPositionUnknown;
    private GameStateModel _current = GameStateModel.Initial;

    public GameStateManager(
        IEnumerable<IGameStateDataProvider> providers,
        TimeProvider timeProvider,
        ILogger<GameStateManager> logger,
        IOptions<GameStateSettings>? settings = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _providers = [.. providers.OrderByDescending(p => p.Priority).ThenBy(p => p.Name, StringComparer.Ordinal)];
        _timeProvider = timeProvider;
        _logger = logger;
        _verifier = new VisualStateVerifier(settings?.Value.VisualVerification ?? new VisualVerificationSettings());
        _playerRelativeWhenPositionUnknown = settings?.Value.PlayerRelativeWhenPositionUnknown ?? false;
    }

    /// <summary>Registered providers, highest priority first.</summary>
    public IReadOnlyList<IGameStateDataProvider> Providers => _providers;

    public GameStateModel Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event EventHandler<GameStateChangedEventArgs>? Changed;

    public GameStateModel Refresh()
    {
        GameStateModel previous;
        GameStateModel next;
        lock (_sync)
        {
            previous = _current;
            var candidate = Build(previous);
            if (candidate.HasSameContent(previous))
            {
                return previous;
            }

            next = candidate with { Sequence = previous.Sequence + 1, Timestamp = _timeProvider.GetUtcNow() };
            _current = next;
        }

        Publish(previous, next);
        return next;
    }

    private GameStateModel Build(GameStateModel previous)
    {
        var inputs = _providers.Select(p => (Collect(p), p.Priority)).ToArray();

        // Visual verification compares the providers' own values, before they are merged (independent sources only).
        var verificationIssues = new List<StateValidationIssue>();
        var verification = _verifier.Verify(inputs, verificationIssues);

        var merged = GameStateMerger.Merge(inputs);
        merged.Issues.AddRange(verificationIssues);
        var (player, monsters) = GameStateValidator.Validate(merged.Player, merged.Monsters, merged.Issues);

        // A value removed by validation no longer has a source.
        var positionSource = player.Position is null ? null : merged.Sources.Position;

        // Screen-only play: no source knows the position, so the player is assumed at the screen anchor. A real position
        // (memory, simulation) always wins; without a game window there is no screen to be relative to.
        if (_playerRelativeWhenPositionUnknown && player.Position is null && merged.Client.IsWindowAvailable)
        {
            player = player with { Position = PlayerRelative.Origin };
            positionSource = GameDataSourceKind.PlayerRelative;
        }

        var status = GameStateValidator.DetermineStatus(merged.AnyAvailable, merged.Client, player, merged.Issues);
        var sources = new PlayerValueSources(
            player.Hp is null ? null : merged.Sources.Hp,
            player.Mp is null ? null : merged.Sources.Mp,
            positionSource);
        return new GameStateModel(previous.Sequence, previous.Timestamp, status, merged.Client, player, monsters, merged.Issues, merged.Providers)
        {
            ValueSources = sources,
            Verification = verification,
        };
    }

    private GameStateContribution Collect(IGameStateDataProvider provider)
    {
        try
        {
            var contribution = provider.Collect();
            if (_failingProviders.Remove(provider.Name))
            {
                LogProviderRecovered(provider.Name);
            }

            return contribution;
        }
        catch (Exception ex)
        {
            // A failing provider must not take the whole game state down. It is reported as a warning (and as
            // unavailable in Providers): if the remaining providers still supply valid core data the state can be Ready;
            // if the failing provider was the only source, core data is missing and the state is Partial anyway.
            if (_failingProviders.Add(provider.Name))
            {
                LogProviderFailed(ex, provider.Name);
            }

            return GameStateContribution.Unavailable(
                provider.Name,
                provider.Kind,
                ex.Message,
                [new StateValidationIssue(ValidationSeverity.Warning, provider.Name, $"Provider failed: {ex.Message}")]);
        }
    }

    private void Publish(GameStateModel previous, GameStateModel next)
    {
        if (previous.Status != next.Status)
        {
            LogStatusChanged(previous.Status.ToString(), next.Status.ToString(), next.Issues.Count);
        }

        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        var args = new GameStateChangedEventArgs(previous, next);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<GameStateChangedEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                LogSubscriberFailed(ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Game state {Previous} -> {Current} ({IssueCount} issue(s))")]
    private partial void LogStatusChanged(string previous, string current, int issueCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Game state provider {Provider} failed")]
    private partial void LogProviderFailed(Exception exception, string provider);

    [LoggerMessage(Level = LogLevel.Information, Message = "Game state provider {Provider} recovered")]
    private partial void LogProviderRecovered(string provider);

    [LoggerMessage(Level = LogLevel.Error, Message = "A game state subscriber threw an exception")]
    private partial void LogSubscriberFailed(Exception exception);
}
