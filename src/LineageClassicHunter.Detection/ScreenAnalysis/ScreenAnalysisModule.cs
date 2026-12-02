using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Detection.Configuration;
using LineageClassicHunter.Infrastructure.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Detection.ScreenAnalysis;

/// <summary>
/// Lifecycle participant for screen analysis: refreshes <see cref="ScreenAnalysisDataProvider"/> on a background worker.
/// Order 350: after Windows Integration (200, the window to capture) and before the Game State Provider (400), which
/// collects the latest result.
/// </summary>
internal sealed partial class ScreenAnalysisModule : IApplicationModule, IPerformanceSource, IAsyncDisposable, IDisposable
{
    public const int ModuleOrder = 350;

    private readonly ScreenAnalysisDataProvider _provider;
    private readonly ScreenAnalysisSettings _settings;
    private readonly PollingWorker _worker;
    private readonly ILogger<ScreenAnalysisModule> _logger;

    public ScreenAnalysisModule(
        ScreenAnalysisDataProvider provider,
        IOptions<ScreenAnalysisSettings> settings,
        TimeProvider timeProvider,
        ILogger<ScreenAnalysisModule> logger)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(settings);

        _provider = provider;
        _settings = settings.Value;
        _logger = logger;
        _worker = new PollingWorker(Name, _settings.PollingInterval, () => provider.Refresh(), timeProvider, logger);
    }

    public string Name => "Screen Analysis";

    public int Order => ModuleOrder;

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _provider.Refresh(); // Reports "disabled"/"not configured" at once.
        if (_settings.Enabled && _settings.IsConfigured)
        {
            _worker.Start();
            LogStarted(_worker.Interval.TotalMilliseconds);
        }

        return Task.CompletedTask;
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken)
    {
        if (_worker.IsRunning)
        {
            await _worker.StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Performance metrics for Module 10: the worker's timings and the last analysis time.</summary>
    public IReadOnlyList<PerformanceMetric> Sample() =>
    [
        .. _worker.Metrics.Describe().Select(m => new PerformanceMetric(Name, m.Name, m.Value, m.Unit)),
        new(Name, "Frame analysis", Math.Round(_provider.LastAnalysis.TotalMilliseconds, 3), "ms"),
    ];

    public ValueTask DisposeAsync() => _worker.DisposeAsync();

    public void Dispose() => _worker.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "Screen analysis started (every {IntervalMs} ms)")]
    private partial void LogStarted(double intervalMs);
}
