namespace LineageClassicHunter.Abstractions.WindowsIntegration;

/// <summary>
/// Module 2 (Windows Integration): identifies and tracks the game window
/// (handle, bounds, visibility, focus, responsiveness) via Win32 API / P/Invoke.
/// </summary>
/// <remarks>
/// Tracks the top-level window of the process selected by <see cref="IProcessMonitor"/>.
/// Candidates must be visible, unowned and not tool windows, and match the optional configured
/// class name and title filters. The largest is chosen, and once chosen, a window stays tracked
/// while it remains a valid candidate. Read-only: this interface never moves, focuses or sends input to the window.
/// </remarks>
public interface IWindowTracker
{
    /// <summary>The latest tracking result.</summary>
    GameWindowSnapshot Current { get; }

    /// <summary>Raised when <see cref="Current"/> changes (including moves, resizes and focus changes). May be raised on any thread.</summary>
    event EventHandler<GameWindowChangedEventArgs>? Changed;

    /// <summary>Re-evaluates the game window now and returns the result. Thread-safe; never throws for OS errors.</summary>
    GameWindowSnapshot Refresh();
}
