using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Monitoring;

namespace LineageClassicHunter.Decision;

/// <summary>
/// Lifecycle participant for Module 7. The advisor is event-driven (it re-evaluates when the game state or tracking
/// changes), so the module only connects and disconnects it.
/// </summary>
internal sealed class DecisionModule(DecisionAdvisor advisor) : IApplicationModule, IPerformanceSource
{
    public const int ModuleOrder = 700;

    public string Name => "Decision Engine";

    public int Order => ModuleOrder;

    /// <summary>Performance metrics for Module 10: the advisor's evaluation timings (it is event-driven).</summary>
    public IReadOnlyList<PerformanceMetric> Sample() =>
        [.. advisor.EvaluationMetrics.Describe().Select(m => new PerformanceMetric(Name, m.Name, m.Value, m.Unit))];

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        advisor.Start();
        return Task.CompletedTask;
    }

    public Task ShutdownAsync(CancellationToken cancellationToken)
    {
        advisor.Stop();
        return Task.CompletedTask;
    }
}
