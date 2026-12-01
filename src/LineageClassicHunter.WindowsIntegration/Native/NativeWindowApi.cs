using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.Geometry;

namespace LineageClassicHunter.WindowsIntegration.Native;

/// <summary><see cref="INativeWindowApi"/> over user32. Read-only queries.</summary>
internal sealed unsafe class NativeWindowApi : INativeWindowApi
{
    private const int MaxClassNameLength = 256;
    private const int StackTextLimit = 512;

    public IReadOnlyList<nint> GetTopLevelWindows(int processId) => Enumerate((uint)processId);

    public IReadOnlyList<nint> GetAllTopLevelWindows() => Enumerate(null);

    private static List<nint> Enumerate(uint? processId)
    {
        var state = new EnumerationState(processId);
        var handle = GCHandle.Alloc(state);
        try
        {
            NativeMethods.EnumWindows(&CollectWindowsForProcess, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return state.Windows;
    }

    public NativeWindowInfo? GetWindowInfo(nint handle)
    {
        if (!NativeMethods.IsWindow(handle) || !NativeMethods.GetWindowRect(handle, out var windowRect))
        {
            return null;
        }

        NativeMethods.GetWindowThreadProcessId(handle, out var processId);
        NativeMethods.GetClientRect(handle, out var clientRect);
        var clientOrigin = default(NativeMethods.Point);
        NativeMethods.ClientToScreen(handle, ref clientOrigin);
        var extendedStyle = (long)NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle);

        return new NativeWindowInfo(
            handle,
            (int)processId,
            GetTitle(handle),
            GetClassName(handle),
            new ScreenRectangle(windowRect.Left, windowRect.Top, windowRect.Right - windowRect.Left, windowRect.Bottom - windowRect.Top),
            new ScreenRectangle(clientOrigin.X, clientOrigin.Y, clientRect.Right - clientRect.Left, clientRect.Bottom - clientRect.Top),
            (int)NativeMethods.GetDpiForWindow(handle),
            NativeMethods.IsWindowVisible(handle),
            NativeMethods.IsIconic(handle),
            NativeMethods.IsZoomed(handle),
            NativeMethods.GetWindow(handle, NativeMethods.GwOwner) != 0,
            (extendedStyle & NativeMethods.WsExToolWindow) != 0,
            NativeMethods.IsHungAppWindow(handle));
    }

    public nint GetForegroundWindow() => NativeMethods.GetForegroundWindow();

    [UnmanagedCallersOnly]
    private static int CollectWindowsForProcess(nint window, nint lParam)
    {
        var state = (EnumerationState)GCHandle.FromIntPtr(lParam).Target!;
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (state.ProcessId is null || processId == state.ProcessId)
        {
            state.Windows.Add(window);
        }

        return 1; // Continue enumeration.
    }

    private static string GetTitle(nint handle)
    {
        var length = NativeMethods.GetWindowTextLength(handle);
        if (length <= 0)
        {
            return string.Empty;
        }

        Span<char> buffer = length < StackTextLimit ? stackalloc char[length + 1] : new char[length + 1];
        fixed (char* pointer = buffer)
        {
            var copied = NativeMethods.GetWindowText(handle, pointer, buffer.Length);
            return new string(buffer[..Math.Max(copied, 0)]);
        }
    }

    private static string GetClassName(nint handle)
    {
        Span<char> buffer = stackalloc char[MaxClassNameLength];
        fixed (char* pointer = buffer)
        {
            var copied = NativeMethods.GetClassName(handle, pointer, buffer.Length);
            return new string(buffer[..Math.Max(copied, 0)]);
        }
    }

    /// <param name="processId">Only windows of this process; <c>null</c> for all windows.</param>
    private sealed class EnumerationState(uint? processId)
    {
        public uint? ProcessId { get; } = processId;

        public List<nint> Windows { get; } = [];
    }
}
