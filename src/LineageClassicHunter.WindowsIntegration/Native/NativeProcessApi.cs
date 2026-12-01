using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using Microsoft.Win32.SafeHandles;

namespace LineageClassicHunter.WindowsIntegration.Native;

/// <summary>
/// <see cref="INativeProcessApi"/> over <see cref="Process"/> and kernel32. Opens processes with
/// <c>PROCESS_QUERY_LIMITED_INFORMATION</c> only, which cannot read or write process memory.
/// </summary>
internal sealed class NativeProcessApi : INativeProcessApi
{
    private const int MaxPathLength = 32_767;

    public IReadOnlyList<NativeProcessEntry> GetProcessesByName(string processName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processName);

        var processes = Process.GetProcessesByName(processName);
        var entries = new List<NativeProcessEntry>(processes.Length);
        foreach (var process in processes)
        {
            using (process)
            {
                try
                {
                    entries.Add(new NativeProcessEntry(process.Id, process.ProcessName, process.SessionId));
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // The process exited between enumeration and the query; skip it.
                }
            }
        }

        return entries;
    }

    public NativeProcessDetails? QueryDetails(int processId)
    {
        using var handle = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, (uint)processId);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            return error switch
            {
                NativeMethods.ErrorInvalidParameter => null, // No such process.
                NativeMethods.ErrorAccessDenied => NativeProcessDetails.Restricted(
                    "Access denied by the operating system (the process may be elevated or protected)."),
                _ => NativeProcessDetails.Restricted($"Process query failed (Win32 error {error})."),
            };
        }

        DateTimeOffset? startTime = null;
        if (NativeMethods.GetProcessTimes(handle, out var creation, out var exit, out _, out _))
        {
            if (exit != 0)
            {
                return null; // The process has exited; a handle merely keeps its object alive.
            }

            startTime = DateTimeOffset.FromFileTime(creation);
        }

        return new NativeProcessDetails(startTime, QueryImagePath(handle), QueryBitness(handle), false, null);
    }

    public string? GetProcessName(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null; // Exited (or never existed).
        }
    }

    private static unsafe string? QueryImagePath(SafeProcessHandle handle)
    {
        var buffer = new char[MaxPathLength];
        var size = (uint)buffer.Length;
        fixed (char* pointer = buffer)
        {
            return NativeMethods.QueryFullProcessImageName(handle, 0, pointer, ref size)
                ? new string(buffer, 0, (int)size)
                : null;
        }
    }

    private static ProcessBitness QueryBitness(SafeProcessHandle handle)
    {
        if (!NativeMethods.IsWow64Process2(handle, out var processMachine, out var nativeMachine))
        {
            return ProcessBitness.Unknown;
        }

        // processMachine is UNKNOWN when the process is not running under WOW64 (it is native).
        if (processMachine != NativeMethods.ImageFileMachineUnknown)
        {
            return ProcessBitness.Bit32;
        }

        return nativeMachine == NativeMethods.ImageFileMachineI386 ? ProcessBitness.Bit32 : ProcessBitness.Bit64;
    }
}
