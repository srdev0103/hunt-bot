using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Detection.Configuration;
using LineageClassicHunter.Infrastructure.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Detection;

/// <summary>Lifecycle participant for Module 5: runs detection periodically while the application runs.</summary>
internal sealed partial class DetectionModule : IApplicationModule, IAsyncDisposable, IDisposable
{
    public const int ModuleOrder = 500;

    private readonly PollingWorker _worker;
    private readonly ILogger<DetectionModule> _logger;

    public DetectionModule(IMonsterDetector detector, IOptions<DetectionSettings> settings, TimeProvider timeProvider, ILogger<DetectionModule> logger)
    {
        ArgumentNullException.ThrowIfNull(detector);
        ArgumentNullException.ThrowIfNull(settings);

        _logger = logger;
        _worker = new PollingWorker(Name, settings.Value.PollingInterval, () => detector.Detect(), timeProvider, logger);
    }

    public string Name => "Detection";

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

    public ValueTask DisposeAsync() => _worker.DisposeAsync();

    public void Dispose() => _worker.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "Monster detection started (every {IntervalMs} ms)")]
    private partial void LogStarted(double intervalMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Monster detection stopped")]
    private partial void LogStopped();
}
