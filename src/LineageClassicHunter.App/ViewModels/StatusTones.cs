using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.App.ViewModels;

/// <summary>Colour of a dashboard status indicator. The view maps each tone to a theme brush.</summary>
public enum StatusTone
{
    /// <summary>Off, idle or not applicable (grey).</summary>
    Inactive = 0,

    /// <summary>Working as intended (green).</summary>
    Good,

    /// <summary>Usable but needs attention, or in transition (amber).</summary>
    Warning,

    /// <summary>Failed or blocked (red).</summary>
    Error,
}

/// <summary>
/// Maps service snapshots to <see cref="StatusTone"/>s. The classification itself is Module 10's
/// <see cref="HealthRules"/> (one definition for the dashboard and the runtime status monitor); this only picks the colour.
/// </summary>
public static class StatusTones
{
    public static StatusTone Of(HealthLevel health) => health switch
    {
        HealthLevel.Good => StatusTone.Good,
        HealthLevel.Warning => StatusTone.Warning,
        HealthLevel.Error => StatusTone.Error,
        _ => StatusTone.Inactive,
    };

    public static StatusTone Of(ApplicationState state) => Of(HealthRules.Of(state));

    public static StatusTone Of(GameProcessSnapshot snapshot) => Of(HealthRules.Of(snapshot));

    public static StatusTone Of(GameWindowSnapshot snapshot) => Of(HealthRules.Of(snapshot));

    public static StatusTone Of(MemoryInspectionSnapshot snapshot) => Of(HealthRules.Of(snapshot));

    public static StatusTone Of(GameState state) => Of(HealthRules.Of(state));

    public static StatusTone Of(HuntingSnapshot hunting) => Of(HealthRules.Of(hunting));

    public static StatusTone Of(AutomationSnapshot automation) => Of(HealthRules.Of(automation));
}
