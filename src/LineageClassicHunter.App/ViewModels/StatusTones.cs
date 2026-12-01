using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.MemoryInspection;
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

/// <summary>Maps service snapshots to <see cref="StatusTone"/>s.</summary>
public static class StatusTones
{
    public static StatusTone Of(ApplicationState state) => state switch
    {
        ApplicationState.Running => StatusTone.Good,
        ApplicationState.Starting or ApplicationState.Stopping => StatusTone.Warning,
        ApplicationState.Faulted => StatusTone.Error,
        _ => StatusTone.Inactive,
    };

    public static StatusTone Of(GameProcessSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Status switch
        {
            GameProcessStatus.Running => snapshot.Process?.IsInformationRestricted == true ? StatusTone.Warning : StatusTone.Good,
            GameProcessStatus.NotConfigured or GameProcessStatus.SelectionRequired => StatusTone.Warning,
            GameProcessStatus.Error => StatusTone.Error,
            _ => StatusTone.Inactive,
        };
    }

    public static StatusTone Of(GameWindowSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Status switch
        {
            GameWindowStatus.Available when snapshot.Window is { State: GameWindowState.Minimized } or { IsResponding: false } => StatusTone.Warning,
            GameWindowStatus.Available => StatusTone.Good,
            GameWindowStatus.NotFound => StatusTone.Warning,
            GameWindowStatus.Error => StatusTone.Error,
            _ => StatusTone.Inactive,
        };
    }

    public static StatusTone Of(MemoryInspectionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Status switch
        {
            MemoryInspectionStatus.Attached when snapshot.ValidFieldCount < snapshot.Fields.Count => StatusTone.Warning,
            MemoryInspectionStatus.Attached => StatusTone.Good,
            MemoryInspectionStatus.AccessDenied or MemoryInspectionStatus.Unsupported or MemoryInspectionStatus.Error => StatusTone.Error,
            _ => StatusTone.Inactive,
        };
    }

    public static StatusTone Of(GameState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        return state.Sequence == 0
            ? StatusTone.Inactive
            : state.Status switch
            {
                GameStateStatus.Ready => StatusTone.Good,
                GameStateStatus.Partial => StatusTone.Warning,
                _ => StatusTone.Inactive,
            };
    }

    public static StatusTone Of(HuntingSnapshot hunting)
    {
        ArgumentNullException.ThrowIfNull(hunting);

        return hunting.State switch
        {
            HuntingState.Error => StatusTone.Error,
            HuntingState.Paused => StatusTone.Warning,
            _ when hunting.IsActive => StatusTone.Good,
            _ => StatusTone.Inactive,
        };
    }

    public static StatusTone Of(AutomationSnapshot automation)
    {
        ArgumentNullException.ThrowIfNull(automation);

        return automation.Status switch
        {
            AutomationStatus.Executing => StatusTone.Good,
            AutomationStatus.WaitingForWindow => StatusTone.Warning,
            AutomationStatus.Faulted => StatusTone.Error,
            _ => StatusTone.Inactive,
        };
    }
}
