using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.MemoryInspection.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection;

/// <summary>
/// Lifecycle participant for Module 3: refreshes <see cref="IMemoryInspector"/> on a background task
/// at <see cref="MemoryInspectionSettings.PollingIntervalMilliseconds"/> while the application runs.
/// </summary>
/// <remarks>Starts after Windows Integration (order 200), whose process selection it depends on.</remarks>
internal sealed partial class MemoryInspectionModule : IApplicationModule, IAsyncDisposable, IDisposable
{
    public const int ModuleOrder = 300;

    private static readonly TimeSpan SynchronousDisposeTimeout = TimeSpan.FromSeconds(5);

    private readonly IMemoryInspector _inspector;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MemoryInspectionModule> _logger;
    private readonly TimeSpan _pollingInterval;
    private readonly Lock _sync = new();
    private CancellationTokenSource? _cancellation;
    private Task? _pollingLoop;

    public MemoryInspectionModule(
        IMemoryInspector inspector,
        IOptions<MemoryInspectionSettings> settings,
        TimeProvider timeProvider,
        ILogger<MemoryInspectionModule> logger)
    {
        ArgumentNullException.ThrowIfNull(inspector);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _inspector = inspector;
        _timeProvider = timeProvider;
        _logger = logger;
        _pollingInterval = settings.Value.PollingInterval;
    }

    public string Name => "Memory Inspection";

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
                throw new InvalidOperationException("Memory inspection polling is already running.");
            }

            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _pollingLoop = Task.Run(() => RunPollingLoopAsync(token), CancellationToken.None);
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
            _inspector.Refresh();
        }
        catch (ObjectDisposedException)
        {
            // The container is shutting down.
        }
        catch (Exception ex)
        {
            LogPollFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Memory inspection polling started (every {IntervalMs} ms)")]
    private partial void LogStarted(double intervalMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Memory inspection polling stopped")]
    private partial void LogStopped();

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error while polling memory inspection")]
    private partial void LogPollFailed(Exception exception);
}
