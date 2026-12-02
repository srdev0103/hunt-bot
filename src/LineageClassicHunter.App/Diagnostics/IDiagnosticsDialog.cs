namespace LineageClassicHunter.App.Diagnostics;

/// <summary>Opens the Diagnostics window (Module 10's runtime status, performance, errors, statistics and report).</summary>
public interface IDiagnosticsDialog
{
    /// <summary>Shows the window, or brings it to the front when it is already open (it is modeless).</summary>
    void Show();
}
