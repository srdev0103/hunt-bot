using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.Abstractions.Monitoring;

/// <summary>Health of one part of the application.</summary>
public enum HealthLevel
{
    /// <summary>Off, idle or not applicable.</summary>
    Inactive = 0,

    /// <summary>Working as intended.</summary>
    Good,

    /// <summary>Usable but needs attention, or in transition.</summary>
    Warning,

    /// <summary>Failed or blocked.</summary>
    Error,
}

/// <summary>
/// The single definition of how each module's snapshot maps to a <see cref="HealthLevel"/> (Module 10, runtime status
/// monitoring). Pure and deterministic; used by the runtime status monitor and by the dashboard's status indicators.
/// </summary>
public static class HealthRules
{
    public static HealthLevel Of(ApplicationState state) => state switch
    {
        ApplicationState.Running => HealthLevel.Good,
        ApplicationState.Starting or ApplicationState.Stopping => HealthLevel.Warning,
        ApplicationState.Faulted => HealthLevel.Error,
        _ => HealthLevel.Inactive,
    };

    public static HealthLevel Of(GameProcessSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Status switch
        {
            GameProcessStatus.Running => snapshot.Process?.IsInformationRestricted == true ? HealthLevel.Warning : HealthLevel.Good,
            GameProcessStatus.NotConfigured or GameProcessStatus.SelectionRequired => HealthLevel.Warning,
            GameProcessStatus.Error => HealthLevel.Error,
            _ => HealthLevel.Inactive,
        };
    }

    public static HealthLevel Of(GameWindowSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Status switch
        {
            GameWindowStatus.Available when snapshot.Window is { State: GameWindowState.Minimized } or { IsResponding: false } => HealthLevel.Warning,
            GameWindowStatus.Available => HealthLevel.Good,
            GameWindowStatus.NotFound => HealthLevel.Warning,
            GameWindowStatus.Error => HealthLevel.Error,
            _ => HealthLevel.Inactive,
        };
    }

    public static HealthLevel Of(MemoryInspectionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Status switch
        {
            MemoryInspectionStatus.Attached when snapshot.ValidFieldCount < snapshot.Fields.Count => HealthLevel.Warning,
            MemoryInspectionStatus.Attached => HealthLevel.Good,
            MemoryInspectionStatus.AccessDenied or MemoryInspectionStatus.Unsupported or MemoryInspectionStatus.Error => HealthLevel.Error,
            _ => HealthLevel.Inactive,
        };
    }

    public static HealthLevel Of(GameState.GameState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        return state.Sequence == 0
            ? HealthLevel.Inactive
            : state.Status switch
            {
                // Usable, but memory and screen disagree: a memory offset is probably wrong.
                GameStateStatus.Ready when state.Verification.Overall == VerificationStatus.Mismatch => HealthLevel.Warning,
                GameStateStatus.Ready => HealthLevel.Good,
                GameStateStatus.Partial => HealthLevel.Warning,
                _ => HealthLevel.Inactive,
            };
    }

    public static HealthLevel Of(DetectionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Status switch
        {
            DetectionStatus.Ok => HealthLevel.Good,
            DetectionStatus.CaptureFailed or DetectionStatus.Error => HealthLevel.Error,
            _ => HealthLevel.Inactive, // Disabled, not configured, or no window to capture: supplementary, so not a fault.
        };
    }

    public static HealthLevel Of(HuntingSnapshot hunting)
    {
        ArgumentNullException.ThrowIfNull(hunting);

        return hunting.State switch
        {
            HuntingState.Error => HealthLevel.Error,
            HuntingState.Paused => HealthLevel.Warning,
            _ when hunting.IsActive => HealthLevel.Good,
            _ => HealthLevel.Inactive,
        };
    }

    public static HealthLevel Of(AutomationSnapshot automation)
    {
        ArgumentNullException.ThrowIfNull(automation);

        return automation.Status switch
        {
            AutomationStatus.Executing => HealthLevel.Good,
            AutomationStatus.WaitingForWindow => HealthLevel.Warning,
            AutomationStatus.Faulted => HealthLevel.Error,
            _ => HealthLevel.Inactive,
        };
    }

    /// <summary>The worst level among <paramref name="levels"/> (Error over Warning over Good over Inactive).</summary>
    public static HealthLevel Worst(IEnumerable<HealthLevel> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);
        return levels.DefaultIfEmpty(HealthLevel.Inactive).Max();
    }
}
