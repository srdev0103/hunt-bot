using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.MemoryInspection.Native;
using Microsoft.Win32.SafeHandles;

namespace LineageClassicHunter.MemoryInspection;

/// <summary>
/// Opens read-only memory sessions with <c>PROCESS_QUERY_INFORMATION | PROCESS_VM_READ</c>.
/// If Windows denies those rights, the result is <see cref="MemoryOpenStatus.AccessDenied"/>; nothing else is tried.
/// </summary>
internal sealed class WindowsProcessMemoryProvider : IProcessMemoryProvider
{
    internal const string AccessDeniedDetail =
        "Windows denied read access to the process. If the game runs as administrator, run this application as " +
        "administrator too. If the game is protected by anti-cheat, read access is not available and will not be forced.";

    public MemoryOpenResult Open(int processId)
    {
        var handle = NativeMethods.OpenProcess(NativeMethods.ProcessQueryInformation | NativeMethods.ProcessVmRead, false, (uint)processId);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            return error switch
            {
                NativeMethods.ErrorInvalidParameter => new MemoryOpenResult(MemoryOpenStatus.ProcessNotFound, null, $"Process {processId} does not exist."),
                NativeMethods.ErrorAccessDenied => new MemoryOpenResult(MemoryOpenStatus.AccessDenied, null, AccessDeniedDetail),
                _ => new MemoryOpenResult(MemoryOpenStatus.Failed, null, $"OpenProcess failed with Win32 error {error}."),
            };
        }

        var bitness = QueryBitness(handle);
        if (bitness == ProcessBitness.Bit64 && !Environment.Is64BitProcess)
        {
            handle.Dispose();
            return new MemoryOpenResult(MemoryOpenStatus.Unsupported, null, "A 64-bit process can only be inspected from a 64-bit inspector.");
        }

        return new MemoryOpenResult(MemoryOpenStatus.Opened, new WindowsProcessMemory(handle, processId, bitness), null);
    }

    private static ProcessBitness QueryBitness(SafeProcessHandle handle)
    {
        if (!NativeMethods.IsWow64Process2(handle, out var processMachine, out var nativeMachine))
        {
            return Environment.Is64BitOperatingSystem ? ProcessBitness.Bit64 : ProcessBitness.Bit32;
        }

        if (processMachine != NativeMethods.ImageFileMachineUnknown)
        {
            return ProcessBitness.Bit32; // Running under WOW64.
        }

        return nativeMachine == NativeMethods.ImageFileMachineI386 ? ProcessBitness.Bit32 : ProcessBitness.Bit64;
    }
}
