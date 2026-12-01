using LineageClassicHunter.Abstractions.Geometry;

namespace LineageClassicHunter.Abstractions.WindowsIntegration;

/// <summary>Show state of the game window.</summary>
public enum GameWindowState
{
    Normal = 0,
    Minimized,
    Maximized,
}

/// <summary>Status of game window tracking.</summary>
public enum GameWindowStatus
{
    /// <summary>Not checked yet.</summary>
    Unknown = 0,

    /// <summary>No game process is selected, so there is no window to track.</summary>
    NoProcess,

    /// <summary>The game process has no matching top-level window.</summary>
    NotFound,

    /// <summary>The game window is identified; see <see cref="GameWindowSnapshot.Window"/>.</summary>
    Available,

    /// <summary>Window tracking failed; see <see cref="GameWindowSnapshot.Detail"/>.</summary>
    Error,
}

/// <summary>Information about the tracked game window. Coordinates are physical screen pixels.</summary>
/// <param name="Handle">Window handle (HWND).</param>
/// <param name="ProcessId">Owning process ID.</param>
/// <param name="Title">Window caption.</param>
/// <param name="ClassName">Win32 window class name.</param>
/// <param name="WindowBounds">Outer window rectangle, including the frame.</param>
/// <param name="ClientBounds">Client area (game render area) in screen coordinates.</param>
/// <param name="Dpi">DPI of the monitor the window is on (96 = 100%).</param>
/// <param name="State">Normal, minimized or maximized.</param>
/// <param name="IsVisible">The window has the WS_VISIBLE style.</param>
/// <param name="IsForeground">The window is the current foreground window.</param>
/// <param name="IsResponding">False when Windows considers the window hung.</param>
public sealed record GameWindowInfo(
    nint Handle,
    int ProcessId,
    string Title,
    string ClassName,
    ScreenRectangle WindowBounds,
    ScreenRectangle ClientBounds,
    int Dpi,
    GameWindowState State,
    bool IsVisible,
    bool IsForeground,
    bool IsResponding);

/// <summary>Immutable view of the current game window tracking result.</summary>
public sealed record GameWindowSnapshot(GameWindowStatus Status, GameWindowInfo? Window, string? Detail)
{
    public static GameWindowSnapshot Initial { get; } = new(GameWindowStatus.Unknown, null, null);
}

/// <summary>Raised when the <see cref="GameWindowSnapshot"/> changes.</summary>
public sealed class GameWindowChangedEventArgs(GameWindowSnapshot previous, GameWindowSnapshot current) : EventArgs
{
    public GameWindowSnapshot Previous { get; } = previous;

    public GameWindowSnapshot Current { get; } = current;
}
