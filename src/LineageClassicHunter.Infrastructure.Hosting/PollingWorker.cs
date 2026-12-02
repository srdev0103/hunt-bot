using Microsoft.Extensions.Logging;

namespace LineageClassicHunter.Infrastructure.Hosting;

/// <summary>
/// Runs a synchronous poll action on a background task at a fixed interval until stopped.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The first poll runs immediately; then one poll per <see cref="PeriodicTimer"/> tick (missed ticks are not queued up).</item>
/// <item>Exceptions from the poll action are logged and polling continues. <see cref="ObjectDisposedException"/> ends
/// the loop quietly (the container is shutting down).</item>
/// <item><see cref="StopAsync"/> is cooperative and idempotent; <see cref="Dispose"/> stops synchronously with a bounded wait,
/// for containers disposed synchronously.</item>
/// </list>
/// </remarks>
public sealed partial class PollingWorker : IAsyncDisposable, IDisposable
{
    private static readonly TimeSpan SynchronousStopTimeout = TimeSpan.FromSeconds(5);

    private readonly string _name;
    private readonly Func<CancellationToken, Task> _poll;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly Lock _sync = new();
    private readonly OperationRecorder _metrics;
    private CancellationTokenSource? _cancellation;
    private Task? _loop;

    /// <param name="name">Name used in log messages.</param>
    /// <param name="interval">Time between polls.</param>
    /// <param name="poll">The work to run; should be fast and must not block indefinitely.</param>
    /// <param name="timeProvider">Clock (injectable for tests).</param>
    /// <param name="logger">Logger of the owning component, so messages keep its source context.</param>
    public PollingWorker(string name, TimeSpan interval, Action poll, TimeProvider timeProvider, ILogger logger)
        : this(name, interval, WrapSynchronous(poll), timeProvider, logger)
    {
    }

    /// <summary>
    /// Asynchronous variant: <paramref name="pollAsync"/> receives a token that is cancelled when the worker stops,
    /// so long-running steps (such as input with hold delays) end promptly.
    /// </summary>
    public PollingWorker(string name, TimeSpan interval, Func<CancellationToken, Task> pollAsync, TimeProvider timeProvider, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(pollAsync);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _name = name;
        Interval = interval;
        _poll = pollAsync;
        _timeProvider = timeProvider;
        _logger = logger;
        _metrics = new OperationRecorder(timeProvider);
    }

    public TimeSpan Interval { get; }

    /// <summary>Poll timing counters since creation (kept across Start/Stop); a poll longer than the interval is an overrun.</summary>
    public OperationMetrics Metrics => _metrics.Snapshot();

    /// <summary>True while the polling loop is running.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _loop is { IsCompleted: false };
            }
        }
    }

    /// <exception cref="InvalidOperationException">The worker is already running.</exception>
    public void Start()
    {
        lock (_sync)
        {
            if (_loop is not null)
            {
                throw new InvalidOperationException($"{_name} polling is already running.");
            }

            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _loop = Task.Run(() => RunAsync(token), CancellationToken.None);
        }
    }

    /// <summary>Stops polling and waits for the current poll to finish (bounded by <paramref name="cancellationToken"/>).</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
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
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>Synchronous stop (waits at most a few seconds); never waits on a UI synchronization context.</summary>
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
            loop.Wait(SynchronousStopTimeout);
        }
        catch (AggregateException)
        {
            // The loop handles cancellation itself; poll errors were already logged.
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
            var result = (_cancellation, _loop);
            _cancellation = null;
            _loop = null;
            return result;
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(Interval, _timeProvider);
        try
        {
            do
            {
                var started = _metrics.Start();
                var failed = false;
                try
                {
                    await _poll(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return; // Stopping.
                }
                catch (ObjectDisposedException)
                {
                    return; // A dependency was disposed: the application is shutting down.
                }
                catch (Exception ex)
                {
                    failed = true;
                    LogPollFailed(_logger, ex, _name);
                }

                _metrics.Record(started, failed, Interval);
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private static Func<CancellationToken, Task> WrapSynchronous(Action poll)
    {
        ArgumentNullException.ThrowIfNull(poll);
        return _ =>
        {
            poll();
            return Task.CompletedTask;
        };
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error while polling {Name}")]
    private static partial void LogPollFailed(ILogger logger, Exception exception, string name);
}
