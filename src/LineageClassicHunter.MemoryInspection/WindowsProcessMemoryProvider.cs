using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.MemoryInspection.Native;
using Microsoft.Win32.SafeHandles;

namespace LineageClassicHunter.MemoryInspection;

/// <summary>
/// Opens read-only memory sessions with <c>PROCESS_QUERY_INFORMATION | PROCESS_VM_READ</c> (the minimum for reading;
/// never the write or operation rights). Before the first open it enables <c>SeDebugPrivilege</c> on this process, the
/// standard right that lets an elevated tool read a process owned by another user or running elevated.
/// </summary>
/// <remarks>
/// SeDebugPrivilege only adjusts this process's own token; it does not touch or unprotect the target. A protected process
/// or anti-cheat that strips handle rights in the kernel still denies the read, which is reported as
/// <see cref="MemoryOpenStatus.AccessDenied"/>; nothing is forced.
/// </remarks>
internal sealed class WindowsProcessMemoryProvider : IProcessMemoryProvider
{
    private readonly Lazy<DebugPrivilegeState> _debugPrivilege;

    /// <param name="enableDebugPrivilege">
    /// Enables <c>SeDebugPrivilege</c>; defaults to the real implementation. Injectable so the behaviour can be tested
    /// without depending on whether the test run is elevated.
    /// </param>
    public WindowsProcessMemoryProvider(Func<DebugPrivilegeState>? enableDebugPrivilege = null)
    {
        var enable = enableDebugPrivilege ?? (() => ProcessPrivileges.EnableDebugPrivilege().State);
        _debugPrivilege = new Lazy<DebugPrivilegeState>(enable); // Process-global; enabled once.
    }

    /// <summary>The privilege state after the first open attempt (for diagnostics).</summary>
    internal DebugPrivilegeState DebugPrivilege => _debugPrivilege.Value;

    public MemoryOpenResult Open(int processId)
    {
        var privilege = _debugPrivilege.Value;

        var handle = NativeMethods.OpenProcess(NativeMethods.ProcessQueryInformation | NativeMethods.ProcessVmRead, false, (uint)processId);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            return error switch
            {
                NativeMethods.ErrorInvalidParameter => new MemoryOpenResult(MemoryOpenStatus.ProcessNotFound, null, $"Process {processId} does not exist."),
                NativeMethods.ErrorAccessDenied => new MemoryOpenResult(MemoryOpenStatus.AccessDenied, null, AccessDeniedDetail(privilege)),
                _ => new MemoryOpenResult(MemoryOpenStatus.Failed, null, $"OpenProcess failed with Win32 error {error} ({ErrorName(error)})."),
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

    /// <summary>The access-denied explanation, which depends on whether SeDebugPrivilege could be enabled.</summary>
    internal static string AccessDeniedDetail(DebugPrivilegeState privilege) => privilege switch
    {
        // Not elevated (the token does not even hold the privilege): elevation is the legitimate next step.
        DebugPrivilegeState.NotHeld =>
            "Windows denied read access. SeDebugPrivilege is not available to this process — run this application as " +
            "administrator (and if the game itself runs elevated, that is required to read it).",

        // Elevated with SeDebugPrivilege active and still denied: the process is genuinely protected.
        DebugPrivilegeState.Enabled =>
            "Windows denied read access even with SeDebugPrivilege enabled: the process is protected (for example by " +
            "anti-cheat or as a protected process). Read access is not available and will not be forced.",

        _ =>
            "Windows denied read access to the process. If the game runs as administrator, run this application as " +
            "administrator too. If the game is protected by anti-cheat, read access is not available and will not be forced.",
    };

    private static string ErrorName(int error) => error switch
    {
        NativeMethods.ErrorAccessDenied => "ERROR_ACCESS_DENIED",
        NativeMethods.ErrorInvalidParameter => "ERROR_INVALID_PARAMETER",
        NativeMethods.ErrorPartialCopy => "ERROR_PARTIAL_COPY",
        NativeMethods.ErrorNoAccess => "ERROR_NOACCESS",
        _ => "unknown",
    };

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
