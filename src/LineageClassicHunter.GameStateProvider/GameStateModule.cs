using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.GameStateProvider.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.GameStateProvider;

/// <summary>
/// Lifecycle participant for Module 4: rebuilds the game state on a background task while the application runs.
/// Starts after Memory Inspection (order 300), whose data it consumes.
/// </summary>
internal sealed partial class GameStateModule : IApplicationModule, IAsyncDisposable, IDisposable
{
    public const int ModuleOrder = 400;

    private static readonly TimeSpan SynchronousDisposeTimeout = TimeSpan.FromSeconds(5);

    private readonly IGameStateProvider _gameState;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<GameStateModule> _logger;
    private readonly TimeSpan _pollingInterval;
    private readonly string _dataSource;
    private readonly Lock _sync = new();
    private CancellationTokenSource? _cancellation;
    private Task? _pollingLoop;

    public GameStateModule(IGameStateProvider gameState, IOptions<GameStateSettings> settings, TimeProvider timeProvider, ILogger<GameStateModule> logger)
    {
        ArgumentNullException.ThrowIfNull(gameState);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _gameState = gameState;
        _timeProvider = timeProvider;
        _logger = logger;
        _pollingInterval = settings.Value.PollingInterval;
        _dataSource = settings.Value.DataSource.ToString();
    }

    public string Name => "Game State";

    public int Order => ModuleOrder;

    public bool IsMonitoring
    {
        get
        {
            lock (_sync)
            {
                return _pollingLoop is { IsCompleted: false };
            }
        }
    }

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_pollingLoop is not null)
            {
                throw new InvalidOperationException("Game state polling is already running.");
            }

            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _pollingLoop = Task.Run(() => RunPollingLoopAsync(token), CancellationToken.None);
        }

        LogStarted(_dataSource, _pollingInterval.TotalMilliseconds);
        return Task.CompletedTask;
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken)
    {
        var (cancellation, loop) = Detach();
        if (cancellation is null || loop is null)
        {
            return;
        }

        try
        {
            await cancellation.CancelAsync().ConfigureAwait(false);
            await loop.WaitAsync(cancellationToken).ConfigureAwait(false);
            LogStopped();
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    public async ValueTask DisposeAsync() => await ShutdownAsync(CancellationToken.None).ConfigureAwait(false);

    public void Dispose()
    {
        var (cancellation, loop) = Detach();
        if (cancellation is null || loop is null)
        {
            return;
        }

        cancellation.Cancel();
        try
        {
            loop.Wait(SynchronousDisposeTimeout);
        }
        catch (AggregateException)
        {
            // Cancellation is handled inside the loop; other errors were logged by Poll().
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    private (CancellationTokenSource? Cancellation, Task? Loop) Detach()
    {
        lock (_sync)
        {
            var result = (_cancellation, _pollingLoop);
            _cancellation = null;
            _pollingLoop = null;
            return result;
        }
    }

    private async Task RunPollingLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_pollingInterval, _timeProvider);
        try
        {
            do
            {
                Poll();
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private void Poll()
    {
        try
        {
            _gameState.Refresh();
        }
        catch (Exception ex)
        {
            LogPollFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Game state updates started (source {DataSource}, every {IntervalMs} ms)")]
    private partial void LogStarted(string dataSource, double intervalMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Game state updates stopped")]
    private partial void LogStopped();

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error while updating the game state")]
    private partial void LogPollFailed(Exception exception);
}
