using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.Geometry;

namespace LineageClassicHunter.Automation.Input;

/// <summary>Win32 declarations for the documented SendInput API.</summary>
internal static unsafe partial class NativeInput
{
    public const uint InputMouse = 0;
    public const uint InputKeyboard = 1;

    public const uint MouseMove = 0x0001;
    public const uint MouseLeftDown = 0x0002;
    public const uint MouseLeftUp = 0x0004;
    public const uint MouseRightDown = 0x0008;
    public const uint MouseRightUp = 0x0010;
    public const uint MouseVirtualDesk = 0x4000;
    public const uint MouseAbsolute = 0x8000;

    public const uint KeyExtended = 0x0001;
    public const uint KeyUp = 0x0002;
    public const uint KeyScanCode = 0x0008;

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const uint MapVkToScanCode = 0;

    /// <summary>INPUT (40 bytes on x64): type, then the MOUSEINPUT/KEYBDINPUT union aligned to 8.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput Mouse;

        [FieldOffset(0)]
        public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    public static ScreenRectangle VirtualScreen() =>
        new(GetSystemMetrics(SmXVirtualScreen), GetSystemMetrics(SmYVirtualScreen), GetSystemMetrics(SmCxVirtualScreen), GetSystemMetrics(SmCyVirtualScreen));

    public static ushort ScanCodeOf(int virtualKey) => (ushort)MapVirtualKey((uint)virtualKey, MapVkToScanCode);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint SendInput(uint count, Input* inputs, int size);

    [LibraryImport("user32.dll")]
    public static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    private static partial uint MapVirtualKey(uint code, uint mapType);
}

/// <summary>Sends raw input events (seam for tests).</summary>
internal interface IInputSender
{
    /// <summary>The virtual desktop (all monitors) in physical pixels, for absolute mouse coordinates.</summary>
    ScreenRectangle VirtualScreen { get; }

    /// <summary>The window that currently has the foreground.</summary>
    nint ForegroundWindow { get; }

    /// <summary>Sends the events; returns how many Windows accepted, plus the Win32 error if fewer.</summary>
    (int Accepted, int Error) Send(NativeInput.Input[] inputs);

    ushort ScanCodeOf(int virtualKey);
}

/// <summary><see cref="IInputSender"/> over user32 SendInput.</summary>
internal sealed unsafe class Win32InputSender : IInputSender
{
    public ScreenRectangle VirtualScreen => NativeInput.VirtualScreen();

    public nint ForegroundWindow => NativeInput.GetForegroundWindow();

    public (int Accepted, int Error) Send(NativeInput.Input[] inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        fixed (NativeInput.Input* pointer = inputs)
        {
            var accepted = (int)NativeInput.SendInput((uint)inputs.Length, pointer, sizeof(NativeInput.Input));
            return (accepted, accepted == inputs.Length ? 0 : Marshal.GetLastPInvokeError());
        }
    }

    public ushort ScanCodeOf(int virtualKey) => NativeInput.ScanCodeOf(virtualKey);
}
