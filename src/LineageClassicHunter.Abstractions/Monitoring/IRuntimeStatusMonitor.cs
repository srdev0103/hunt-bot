using LineageClassicHunter.Abstractions.Application;

namespace LineageClassicHunter.Abstractions.Monitoring;

/// <summary>Health of one module.</summary>
/// <param name="Module">Module name, e.g. "Memory Inspection".</param>
/// <param name="Health">Health level (see <see cref="HealthRules"/>).</param>
/// <param name="Summary">Short status text, e.g. "Attached, 8/8 fields valid".</param>
/// <param name="Since">When the module entered this health level.</param>
public sealed record ModuleHealth(string Module, HealthLevel Health, string Summary, DateTimeOffset Since);

/// <summary>Runtime status of the whole application.</summary>
/// <param name="Timestamp">When it was computed.</param>
/// <param name="Application">The application lifecycle state.</param>
/// <param name="Modules">Every observed module, in pipeline order.</param>
public sealed record RuntimeStatus(DateTimeOffset Timestamp, ApplicationState Application, IReadOnlyList<ModuleHealth> Modules)
{
    public static RuntimeStatus Initial { get; } = new(DateTimeOffset.MinValue, ApplicationState.Created, []);

    /// <summary>The worst module health (the application's own state included).</summary>
    public HealthLevel Overall => HealthRules.Worst(Modules.Select(m => m.Health).Append(HealthRules.Of(Application)));
}

/// <summary>
/// Module 10 (Logging &amp; Monitoring), Runtime Status Monitoring: one consolidated, continuously updated view of every
/// module's health, built from the modules' snapshots with <see cref="HealthRules"/>.
/// </summary>
public interface IRuntimeStatusMonitor
{
    RuntimeStatus Current { get; }

    /// <summary>Raised when any module's health or summary changes. May be raised on any thread.</summary>
    event EventHandler? Changed;
}
