using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Infrastructure.Hosting;
using LineageClassicHunter.Tracking.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Tracking;

/// <summary>
/// Lifecycle participant for Module 6. Tracking is event-driven (it updates when the game state or detections change);
/// a light maintenance timer (<see cref="TrackingSettings.AgeingIntervalMilliseconds"/>) also runs the update, so
/// visual-only tracks age out by time even when no event arrives (e.g. detection stopped because the window lost focus).
/// </summary>
internal sealed class TrackingModule : IApplicationModule, IPerformanceSource, IAsyncDisposable, IDisposable
{
    public const int ModuleOrder = 600;

    private readonly MonsterTracker _tracker;
    private readonly PollingWorker _ageing;

    public TrackingModule(MonsterTracker tracker, IOptions<TrackingSettings> settings, TimeProvider timeProvider, ILogger<TrackingModule> logger)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(settings);

        _tracker = tracker;
        _ageing = new PollingWorker("Tracking ageing", settings.Value.AgeingInterval, () => tracker.Update(), timeProvider, logger);
    }

    public string Name => "Monster Tracking";

    public int Order => ModuleOrder;

    /// <summary>Performance metrics for Module 10: update timings (event-driven and ageing) and the tracked monsters.</summary>
    public IReadOnlyList<PerformanceMetric> Sample() =>
    [
        .. _tracker.UpdateMetrics.Describe().Select(m => new PerformanceMetric(Name, m.Name, m.Value, m.Unit)),
        new(Name, "Tracked monsters", _tracker.Current.Monsters.Count, "count"),
    ];

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _tracker.Start();
        _ageing.Start();
        return Task.CompletedTask;
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken)
    {
        await _ageing.StopAsync(cancellationToken).ConfigureAwait(false);
        _tracker.Stop();
    }

    public ValueTask DisposeAsync() => _ageing.DisposeAsync();

    public void Dispose() => _ageing.Dispose();
}
