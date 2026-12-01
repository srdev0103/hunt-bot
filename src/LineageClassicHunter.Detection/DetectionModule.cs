using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Detection.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Detection;

/// <summary>Lifecycle participant for Module 5: runs detection periodically while the application runs.</summary>
internal sealed partial class DetectionModule : IApplicationModule, IAsyncDisposable, IDisposable
{
    public const int ModuleOrder = 500;

    private static readonly TimeSpan SynchronousDisposeTimeout = TimeSpan.FromSeconds(5);

    private readonly IMonsterDetector _detector;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DetectionModule> _logger;
    private readonly TimeSpan _pollingInterval;
    private readonly Lock _sync = new();
    private CancellationTokenSource? _cancellation;
    private Task? _pollingLoop;

    public DetectionModule(IMonsterDetector detector, IOptions<DetectionSettings> settings, TimeProvider timeProvider, ILogger<DetectionModule> logger)
    {
        ArgumentNullException.ThrowIfNull(detector);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _detector = detector;
        _timeProvider = timeProvider;
        _logger = logger;
        _pollingInterval = settings.Value.PollingInterval;
    }

    public string Name => "Detection";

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
                throw new InvalidOperationException("Detection is already running.");
            }

            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _pollingLoop = Task.Run(() => RunAsync(token), CancellationToken.None);
        }

        LogStarted(_pollingInterval.TotalMilliseconds);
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
            // Cancellation is handled inside the loop.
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

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_pollingInterval, _timeProvider);
        try
        {
            do
            {
                try
                {
                    _detector.Detect();
                }
                catch (ObjectDisposedException)
                {
                    return; // Container shutting down.
                }
                catch (Exception ex)
                {
                    LogPollFailed(ex);
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Monster detection started (every {IntervalMs} ms)")]
    private partial void LogStarted(double intervalMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Monster detection stopped")]
    private partial void LogStopped();

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error during monster detection")]
    private partial void LogPollFailed(Exception exception);
}
