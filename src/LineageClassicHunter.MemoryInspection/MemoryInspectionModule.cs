using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Infrastructure.Hosting;
using LineageClassicHunter.MemoryInspection.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection;

/// <summary>
/// Lifecycle participant for Module 3: refreshes <see cref="IMemoryInspector"/> on a background worker
/// at <see cref="MemoryInspectionSettings.PollingIntervalMilliseconds"/> while the application runs.
/// </summary>
/// <remarks>Starts after Windows Integration (order 200), whose process selection it depends on.</remarks>
internal sealed partial class MemoryInspectionModule : IApplicationModule, IPerformanceSource, IAsyncDisposable, IDisposable
{
    public const int ModuleOrder = 300;

    private readonly PollingWorker _worker;
    private readonly ILogger<MemoryInspectionModule> _logger;
    private readonly IMemoryInspector _inspector;

    public MemoryInspectionModule(
        IMemoryInspector inspector,
        IOptions<MemoryInspectionSettings> settings,
        TimeProvider timeProvider,
        ILogger<MemoryInspectionModule> logger)
    {
        ArgumentNullException.ThrowIfNull(inspector);
        ArgumentNullException.ThrowIfNull(settings);

        _logger = logger;
        _inspector = inspector;
        _worker = new PollingWorker(Name, settings.Value.PollingInterval, () => inspector.Refresh(), timeProvider, logger);
    }

    public string Name => "Memory Inspection";

    public int Order => ModuleOrder;

    public bool IsMonitoring => _worker.IsRunning;

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _worker.Start();
        LogStarted(_worker.Interval.TotalMilliseconds);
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

    /// <summary>Performance metrics for Module 10: the polling worker's timings and the field validity.</summary>
    public IReadOnlyList<PerformanceMetric> Sample() =>
    [
        .. _worker.Metrics.Describe().Select(m => new PerformanceMetric(Name, m.Name, m.Value, m.Unit)),
        new(Name, "Valid fields", _inspector.Current.ValidFieldCount, "count"),
        new(Name, "Configured fields", _inspector.Current.Fields.Count, "count"),
    ];

    public ValueTask DisposeAsync() => _worker.DisposeAsync();

    public void Dispose() => _worker.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "Memory inspection polling started (every {IntervalMs} ms)")]
    private partial void LogStarted(double intervalMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Memory inspection polling stopped")]
    private partial void LogStopped();
}
