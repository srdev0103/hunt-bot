namespace LineageClassicHunter.Abstractions.WindowsIntegration;

/// <summary>
/// Module 2 (Windows Integration): identifies the game process and monitors its
/// lifecycle, availability and status via the Windows Process API.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Identification is configuration-driven (process names); nothing is hard-coded.</item>
/// <item>If exactly one matching process runs, it is selected automatically. If several run,
/// the status is <see cref="GameProcessStatus.SelectionRequired"/> until <see cref="SelectProcess"/> is called.</item>
/// <item>Only the minimum query access right is used. If the OS denies it, the process is still
/// reported, with <see cref="GameProcessInfo.IsInformationRestricted"/> set. Access is never forced.</item>
/// </list>
/// </remarks>
public interface IProcessMonitor
{
    /// <summary>The latest identification result.</summary>
    GameProcessSnapshot Current { get; }

    /// <summary>Raised when <see cref="Current"/> changes. May be raised on any thread.</summary>
    event EventHandler<GameProcessChangedEventArgs>? Changed;

    /// <summary>Re-identifies the game process now and returns the result. Thread-safe; never throws for OS errors.</summary>
    GameProcessSnapshot Refresh();

    /// <summary>Selects one of the current <see cref="GameProcessSnapshot.Candidates"/>.</summary>
    /// <returns><c>false</c> if <paramref name="processId"/> is not a current candidate.</returns>
    bool SelectProcess(int processId);

    /// <summary>Clears a manual selection and re-identifies.</summary>
    void ClearSelection();
}
