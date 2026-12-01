using LineageClassicHunter.Abstractions.Application;

namespace LineageClassicHunter.Tracking;

/// <summary>
/// Lifecycle participant for Module 6. Tracking is event-driven (it updates when the game state or detections
/// change), so the module only connects and disconnects the tracker; there is no polling loop.
/// </summary>
internal sealed class TrackingModule(MonsterTracker tracker) : IApplicationModule
{
    public const int ModuleOrder = 600;

    public string Name => "Monster Tracking";

    public int Order => ModuleOrder;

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
