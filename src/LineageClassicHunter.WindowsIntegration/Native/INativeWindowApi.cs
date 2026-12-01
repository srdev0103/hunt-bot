using LineageClassicHunter.Abstractions.Geometry;

namespace LineageClassicHunter.WindowsIntegration.Native;

/// <summary>Raw properties of a top-level window.</summary>
internal sealed record NativeWindowInfo(
    nint Handle,
    int ProcessId,
    string Title,
    string ClassName,
    ScreenRectangle WindowBounds,
    ScreenRectangle ClientBounds,
    int Dpi,
    bool IsVisible,
    bool IsMinimized,
    bool IsMaximized,
    bool HasOwner,
    bool IsToolWindow,
    bool IsHung);

/// <summary>Thin, mockable wrapper over read-only Win32 window queries.</summary>
internal interface INativeWindowApi
{
    /// <summary>Handles of all top-level windows owned by <paramref name="processId"/>, in Z-order.</summary>
    IReadOnlyList<nint> GetTopLevelWindows(int processId);

    /// <summary>Handles of all top-level windows on the desktop, in Z-order.</summary>
    IReadOnlyList<nint> GetAllTopLevelWindows();

    /// <summary>Window properties, or <c>null</c> if the handle is no longer a window.</summary>
    NativeWindowInfo? GetWindowInfo(nint handle);

    /// <summary>The current foreground window handle (0 if none).</summary>
    nint GetForegroundWindow();
}
