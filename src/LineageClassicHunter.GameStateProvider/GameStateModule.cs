using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.GameStateProvider.Configuration;
using LineageClassicHunter.Infrastructure.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.GameStateProvider;

/// <summary>
/// Lifecycle participant for Module 4: rebuilds the game state on a background worker while the application runs.
/// Starts after Memory Inspection (order 300), whose data it consumes.
/// </summary>
internal sealed partial class GameStateModule : IApplicationModule, IPerformanceSource, IAsyncDisposable, IDisposable
{
    public const int ModuleOrder = 400;

    private readonly PollingWorker _worker;
    private readonly ILogger<GameStateModule> _logger;
    private readonly string _dataSource;
    private readonly IGameStateProvider _gameState;

    public GameStateModule(IGameStateProvider gameState, IOptions<GameStateSettings> settings, TimeProvider timeProvider, ILogger<GameStateModule> logger)
    {
        ArgumentNullException.ThrowIfNull(gameState);
        ArgumentNullException.ThrowIfNull(settings);

        _logger = logger;
        _dataSource = settings.Value.DataSource.ToString();
        _gameState = gameState;
        _worker = new PollingWorker(Name, settings.Value.PollingInterval, () => gameState.Refresh(), timeProvider, logger);
    }

    public string Name => "Game State";

    public int Order => ModuleOrder;

    public bool IsMonitoring => _worker.IsRunning;

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _worker.Start();
        LogStarted(_dataSource, _worker.Interval.TotalMilliseconds);
        return Task.CompletedTask;
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken)
    {
        if (!_worker.IsRunning)
        {
            return;
        }

        await _worker.StopAsync(cancellationToken).ConfigureAwait(false);
        LogStopped();
    }

    /// <summary>Performance metrics for Module 10: the polling worker's timings and the state's issues.</summary>
    public IReadOnlyList<PerformanceMetric> Sample() =>
    [
        .. _worker.Metrics.Describe().Select(m => new PerformanceMetric(Name, m.Name, m.Value, m.Unit)),
        new(Name, "Validation issues", _gameState.Current.Issues.Count, "count"),
    ];

    public ValueTask DisposeAsync() => _worker.DisposeAsync();

    public void Dispose() => _worker.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "Game state updates started (source {DataSource}, every {IntervalMs} ms)")]
    private partial void LogStarted(string dataSource, double intervalMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Game state updates stopped")]
    private partial void LogStopped();
}
