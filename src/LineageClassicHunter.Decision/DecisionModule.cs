using LineageClassicHunter.Abstractions.Application;

namespace LineageClassicHunter.Decision;

/// <summary>
/// Lifecycle participant for Module 7. The advisor is event-driven (it re-evaluates when the game state or tracking
/// changes), so the module only connects and disconnects it.
/// </summary>
internal sealed class DecisionModule(DecisionAdvisor advisor) : IApplicationModule
{
    public const int ModuleOrder = 700;

    public string Name => "Decision Engine";

    public int Order => ModuleOrder;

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
