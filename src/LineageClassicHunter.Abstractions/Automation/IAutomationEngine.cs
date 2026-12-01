using LineageClassicHunter.Abstractions.Hunting;

namespace LineageClassicHunter.Abstractions.Automation;

/// <summary>Execution status of the Automation Engine.</summary>
public enum AutomationStatus
{
    /// <summary>No command to execute.</summary>
    Idle = 0,

    /// <summary>Executing a hunting command.</summary>
    Executing,

    /// <summary>A command is pending, but the game window is not in the foreground (or is minimized): no input is sent.</summary>
    WaitingForWindow,

    /// <summary>Input was halted (pause, stop or error in the Hunting Engine).</summary>
    Halted,

    /// <summary>The last input failed (e.g. blocked by Windows); retried after a back-off.</summary>
    Faulted,

    /// <summary>Automation is disabled in configuration.</summary>
    Disabled,
}

/// <summary>Immutable view of the Automation Engine.</summary>
/// <param name="Sequence">Increments with every published change.</param>
/// <param name="Timestamp">When this snapshot was produced.</param>
/// <param name="Status">Execution status.</param>
/// <param name="Command">The command being executed, if any.</param>
/// <param name="LastInput">Description of the last input sent (e.g. "Left click (812, 455)").</param>
/// <param name="InputsSent">Inputs sent since the application started.</param>
/// <param name="Detail">Explanation (why waiting, why faulted, what was skipped).</param>
public sealed record AutomationSnapshot(
    long Sequence,
    DateTimeOffset Timestamp,
    AutomationStatus Status,
    HuntingCommand? Command,
    string? LastInput,
    long InputsSent,
    string? Detail)
{
    public static AutomationSnapshot Initial { get; } = new(0, DateTimeOffset.MinValue, AutomationStatus.Idle, null, null, 0, null);
}

public sealed class AutomationChangedEventArgs(AutomationSnapshot previous, AutomationSnapshot current) : EventArgs
{
    public AutomationSnapshot Previous { get; } = previous;

    public AutomationSnapshot Current { get; } = current;
}

/// <summary>
/// Module 9 (Automation Engine): action execution and execution-status management. Executes the Hunting Engine's
/// commands as mouse/keyboard input, cancels in-flight input on Halt, and only sends input to the foreground game window.
/// </summary>
public interface IAutomationEngine
{
    AutomationSnapshot Current { get; }

    /// <summary>May be raised on any thread.</summary>
    event EventHandler<AutomationChangedEventArgs>? Changed;
}

/// <summary>
/// Start / Pause / Resume / Stop control for the UI: coordinates the Hunting Engine and the Automation Engine so the
/// UI never drives internal modules directly.
/// </summary>
public interface IHuntingSessionController
{
    HuntingCommandResult Start();

    HuntingCommandResult Pause();

    HuntingCommandResult Resume();

    /// <summary>Stops hunting, cancels any input in progress and releases resources.</summary>
    Task<HuntingCommandResult> StopAsync(CancellationToken cancellationToken = default);
}
