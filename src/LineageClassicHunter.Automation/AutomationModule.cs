using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Monitoring;

namespace LineageClassicHunter.Automation;

/// <summary>
/// Lifecycle participant for Module 9. Starts last and therefore shuts down first: input stops before anything else.
/// </summary>
internal sealed class AutomationModule(AutomationEngine engine) : IApplicationModule, IPerformanceSource
{
    public const int ModuleOrder = 900;

    public string Name => "Automation";

    public int Order => ModuleOrder;

    /// <summary>Performance metrics for Module 10: the executor loop's timings and the inputs sent.</summary>
    public IReadOnlyList<PerformanceMetric> Sample() =>
    [
        .. engine.WorkerMetrics.Describe().Select(m => new PerformanceMetric(Name, m.Name, m.Value, m.Unit)),
        new(Name, "Inputs sent", engine.Current.InputsSent, "count"),
    ];

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        engine.Start();
        return Task.CompletedTask;
    }

    public Task ShutdownAsync(CancellationToken cancellationToken) => engine.StopAsync(cancellationToken);
}
