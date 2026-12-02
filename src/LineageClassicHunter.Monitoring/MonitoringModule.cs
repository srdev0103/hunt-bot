using LineageClassicHunter.Abstractions.Application;

namespace LineageClassicHunter.Monitoring;

/// <summary>
/// Lifecycle participant for Module 10. It has the lowest order, so it starts first and shuts down last: it observes the
/// whole run, including the hunt being stopped while the other modules shut down.
/// </summary>
internal sealed class MonitoringModule(
    HuntingActivityObserver observer,
    HuntingStatisticsMonitor statistics,
    RuntimeStatusMonitor runtime,
    PerformanceMonitor performance) : IApplicationModule
{
    public const int ModuleOrder = 100;

    public string Name => "Logging & Monitoring";

    public int Order => ModuleOrder;

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        statistics.Start(); // Before the observer, so it sees every record the observer produces.
        observer.Start();
        runtime.Start();
        performance.Start();
        return Task.CompletedTask;
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken)
    {
        await performance.StopAsync(cancellationToken).ConfigureAwait(false);
        runtime.Stop();
        observer.Stop();
        statistics.Stop();
    }
}
