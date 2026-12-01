namespace LineageClassicHunter.Abstractions.WindowsIntegration;

/// <summary>A visible top-level application window the user can pick as the game window.</summary>
/// <param name="ProcessId">Owning process ID.</param>
/// <param name="ProcessName">Process name without extension (what <c>WindowsIntegration:GameProcessNames</c> expects).</param>
/// <param name="Title">Window caption.</param>
/// <param name="ClassName">Win32 window class name.</param>
public sealed record WindowCandidate(int ProcessId, string ProcessName, string Title, string ClassName);

/// <summary>
/// Lists windows that could be the game window (the dashboard's "window selection").
/// Read-only: it enumerates windows and process names and opens no process.
/// </summary>
public interface IWindowCandidateProvider
{
    /// <summary>
    /// Visible, unowned, titled top-level windows of other processes, ordered by process name, then title.
    /// </summary>
    IReadOnlyList<WindowCandidate> GetCandidates();
}
