using LineageClassicHunter.Abstractions.Application;

namespace LineageClassicHunter.Automation;

/// <summary>
/// Lifecycle participant for Module 9. Starts last and therefore shuts down first: input stops before anything else.
/// </summary>
internal sealed class AutomationModule(AutomationEngine engine) : IApplicationModule
{
    public const int ModuleOrder = 900;

    public string Name => "Automation";

    public int Order => ModuleOrder;

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        engine.Start();
        return Task.CompletedTask;
    }

    public Task ShutdownAsync(CancellationToken cancellationToken) => engine.StopAsync(cancellationToken);
}
