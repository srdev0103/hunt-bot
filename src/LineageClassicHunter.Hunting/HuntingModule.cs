using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Monitoring;

namespace LineageClassicHunter.Hunting;

/// <summary>
/// Lifecycle participant for Module 8. The engine stays Idle until the user starts a hunt; on application shutdown any
/// running hunt is stopped (halting input) before the modules it depends on shut down.
/// </summary>
internal sealed class HuntingModule(HuntingEngine engine) : IApplicationModule, IPerformanceSource
{
    public const int ModuleOrder = 800;

    public string Name => "Hunting Engine";

    public int Order => ModuleOrder;

    /// <summary>Performance metrics for Module 10: the decision loop's timings and the session's kills.</summary>
    public IReadOnlyList<PerformanceMetric> Sample() =>
    [
        .. engine.WorkerMetrics.Describe().Select(m => new PerformanceMetric(Name, m.Name, m.Value, m.Unit)),
        new(Name, "Confirmed kills", engine.Current.Statistics.ConfirmedKills, "count"),
    ];

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken)
    {
        if (engine.Current.State is not (HuntingState.Idle or HuntingState.Stopped))
        {
            await engine.StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
