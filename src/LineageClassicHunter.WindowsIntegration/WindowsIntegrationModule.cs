using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.WindowsIntegration.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.WindowsIntegration;

/// <summary>
/// Lifecycle participant for Module 2. While the application runs, it polls on a background task:
/// first the process monitor, then the window tracker, so the window always reflects the latest process.
/// </summary>
internal sealed partial class WindowsIntegrationModule : IApplicationModule, IAsyncDisposable, IDisposable
{
    public const int ModuleOrder = 200;

    /// <summary>Upper bound for synchronous disposal; a poll is a few fast Win32 queries.</summary>
    private static readonly TimeSpan SynchronousDisposeTimeout = TimeSpan.FromSeconds(5);

    private readonly IProcessMonitor _processMonitor;
    private readonly IWindowTracker _windowTracker;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WindowsIntegrationModule> _logger;
    private readonly TimeSpan _pollingInterval;
    private readonly Lock _sync = new();
    private CancellationTokenSource? _cancellation;
    private Task? _pollingLoop;

    public WindowsIntegrationModule(
        IProcessMonitor processMonitor,
        IWindowTracker windowTracker,
        IOptions<WindowsIntegrationSettings> settings,
        TimeProvider timeProvider,
        ILogger<WindowsIntegrationModule> logger)
    {
        ArgumentNullException.ThrowIfNull(processMonitor);
        ArgumentNullException.ThrowIfNull(windowTracker);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _processMonitor = processMonitor;
        _windowTracker = windowTracker;
        _timeProvider = timeProvider;
        _logger = logger;
        _pollingInterval = settings.Value.PollingInterval;
    }

    public string Name => "Windows Integration";

    public int Order => ModuleOrder;

    /// <summary>True while the polling loop is running.</summary>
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
                throw new InvalidOperationException("Windows Integration monitoring is already running.");
            }

            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _pollingLoop = Task.Run(() => RunPollingLoopAsync(token), CancellationToken.None);
        }

        LogMonitoringStarted(_pollingInterval.TotalMilliseconds);
        return Task.CompletedTask;
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? cancellation;
        Task? loop;
        lock (_sync)
        {
            cancellation = _cancellation;
            loop = _pollingLoop;
            _cancellation = null;
            _pollingLoop = null;
        }

        if (cancellation is null || loop is null)
        {
            return;
        }

        try
        {
            await cancellation.CancelAsync().ConfigureAwait(false);
            await loop.WaitAsync(cancellationToken).ConfigureAwait(false);
            LogMonitoringStopped();
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    public async ValueTask DisposeAsync() => await ShutdownAsync(CancellationToken.None).ConfigureAwait(false);

    /// <summary>
    /// Synchronous disposal (used when the DI container is disposed synchronously, e.g. on a fatal error).
    /// Stops the loop and waits briefly; it never waits on a UI synchronization context.
    /// </summary>
    public void Dispose()
    {
        CancellationTokenSource? cancellation;
        Task? loop;
        lock (_sync)
        {
            cancellation = _cancellation;
            loop = _pollingLoop;
            _cancellation = null;
            _pollingLoop = null;
        }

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
            // The loop handles cancellation itself; anything else was already logged by Poll().
        }
        finally
        {
            cancellation.Dispose();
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
            _processMonitor.Refresh();
            _windowTracker.Refresh();
        }
        catch (Exception ex)
        {
            // Refresh methods report OS failures as status; this guards against unexpected bugs.
            LogPollFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Game process and window monitoring started (every {IntervalMs} ms)")]
    private partial void LogMonitoringStarted(double intervalMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Game process and window monitoring stopped")]
    private partial void LogMonitoringStopped();

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error while polling game process and window status")]
    private partial void LogPollFailed(Exception exception);
}
