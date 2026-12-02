using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Infrastructure.Hosting;
using LineageClassicHunter.WindowsIntegration.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.WindowsIntegration;

/// <summary>
/// Lifecycle participant for Module 2. While the application runs, it polls on a background worker:
/// first the process monitor, then the window tracker, so the window always reflects the latest process.
/// </summary>
internal sealed partial class WindowsIntegrationModule : IApplicationModule, IPerformanceSource, IAsyncDisposable, IDisposable
{
    public const int ModuleOrder = 200;

    private readonly PollingWorker _worker;
    private readonly ILogger<WindowsIntegrationModule> _logger;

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

        _logger = logger;
        _worker = new PollingWorker(
            Name,
            settings.Value.PollingInterval,
            () =>
            {
                processMonitor.Refresh();
                windowTracker.Refresh();
            },
            timeProvider,
            logger);
    }

    public string Name => "Windows Integration";

    public int Order => ModuleOrder;

    /// <summary>True while the polling loop is running.</summary>
    public bool IsMonitoring => _worker.IsRunning;

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _worker.Start();
        LogMonitoringStarted(_worker.Interval.TotalMilliseconds);
        return Task.CompletedTask;
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken)
    {
        if (!_worker.IsRunning)
        {
            return;
        }

        await _worker.StopAsync(cancellationToken).ConfigureAwait(false);
        LogMonitoringStopped();
    }

    /// <summary>Performance metrics for Module 10: the polling worker's timings.</summary>
    public IReadOnlyList<PerformanceMetric> Sample() =>
    [
        .. _worker.Metrics.Describe().Select(m => new PerformanceMetric(Name, m.Name, m.Value, m.Unit)),
    ];

    public ValueTask DisposeAsync() => _worker.DisposeAsync();

    public void Dispose() => _worker.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "Game process and window monitoring started (every {IntervalMs} ms)")]
    private partial void LogMonitoringStarted(double intervalMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Game process and window monitoring stopped")]
    private partial void LogMonitoringStopped();
}
