using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Monitoring;

namespace LineageClassicHunter.Tracking;

/// <summary>
/// Lifecycle participant for Module 6. Tracking is event-driven (it updates when the game state or detections
/// change), so the module only connects and disconnects the tracker; there is no polling loop.
/// </summary>
internal sealed class TrackingModule(MonsterTracker tracker) : IApplicationModule, IPerformanceSource
{
    public const int ModuleOrder = 600;

    public string Name => "Monster Tracking";

    public int Order => ModuleOrder;

    /// <summary>Performance metrics for Module 10: update timings (tracking is event-driven) and the tracked monsters.</summary>
    public IReadOnlyList<PerformanceMetric> Sample() =>
    [
        .. tracker.UpdateMetrics.Describe().Select(m => new PerformanceMetric(Name, m.Name, m.Value, m.Unit)),
        new(Name, "Tracked monsters", tracker.Current.Monsters.Count, "count"),
    ];

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        tracker.Start();
        return Task.CompletedTask;
    }

    public Task ShutdownAsync(CancellationToken cancellationToken)
    {
        tracker.Stop();
        return Task.CompletedTask;
    }
}
