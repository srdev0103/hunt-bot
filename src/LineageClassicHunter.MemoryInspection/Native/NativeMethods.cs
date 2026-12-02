using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LineageClassicHunter.MemoryInspection.Native;

/// <summary>
/// Source-generated P/Invoke declarations for read-only memory inspection.
/// </summary>
/// <remarks>
/// Access rights requested: <c>PROCESS_QUERY_INFORMATION</c> (needed by VirtualQueryEx and module enumeration)
/// and <c>PROCESS_VM_READ</c> (needed by ReadProcessMemory). <c>PROCESS_VM_WRITE</c> and
/// <c>PROCESS_VM_OPERATION</c> are deliberately never requested, so these sessions cannot modify the target.
/// </remarks>
internal static unsafe partial class NativeMethods
{
    internal const uint ProcessQueryInformation = 0x0400;
    internal const uint ProcessVmRead = 0x0010;

    internal const int ErrorAccessDenied = 5;
    internal const int ErrorBadLength = 24;
    internal const int ErrorInvalidParameter = 87;
    internal const int ErrorPartialCopy = 299;
    internal const int ErrorNoAccess = 998;
    internal const int ErrorNotAllAssigned = 1300;

    internal const uint TokenAdjustPrivileges = 0x0020;
    internal const uint TokenQuery = 0x0008;
    internal const uint SePrivilegeEnabled = 0x00000002;

    /// <summary>The privilege that lets an elevated process open others it otherwise could not (standard debugger right).</summary>
    internal const string SeDebugName = "SeDebugPrivilege";

    internal const uint MemCommit = 0x1000;
    internal const uint MemPrivate = 0x20000;
    internal const uint MemMapped = 0x40000;
    internal const uint MemImage = 0x1000000;

    internal const uint PageNoAccess = 0x01;
    internal const uint PageReadOnly = 0x02;
    internal const uint PageReadWrite = 0x04;
    internal const uint PageWriteCopy = 0x08;
    internal const uint PageExecute = 0x10;
    internal const uint PageExecuteRead = 0x20;
    internal const uint PageExecuteReadWrite = 0x40;
    internal const uint PageExecuteWriteCopy = 0x80;
    internal const uint PageGuard = 0x100;

    internal const uint Th32csSnapModule = 0x00000008;
    internal const uint Th32csSnapModule32 = 0x00000010;

    internal const ushort ImageFileMachineUnknown = 0;
    internal const ushort ImageFileMachineI386 = 0x014C;

    /// <summary>MEMORY_BASIC_INFORMATION (64-bit layout; the inspector runs as a 64-bit process).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryBasicInformation
    {
        public nint BaseAddress;
        public nint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LuidAndAttributes
    {
        public Luid Luid;
        public uint Attributes;
    }

    /// <summary>TOKEN_PRIVILEGES holding exactly one privilege (all we ever adjust).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public LuidAndAttributes Privilege;
    }

    /// <summary>MODULEENTRY32W. Strings are UTF-16, declared as ushort buffers to keep the struct blittable.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ModuleEntry32W
    {
        public uint Size;
        public uint ModuleId;
        public uint ProcessId;
        public uint GlobalUsageCount;
        public uint ProcessUsageCount;
        public nint ModuleBaseAddress;
        public uint ModuleBaseSize;
        public nint ModuleHandle;
        public fixed ushort ModuleName[256];
        public fixed ushort ExePath[260];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ReadProcessMemory(SafeProcessHandle process, nint baseAddress, byte* buffer, nuint size, out nuint bytesRead);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial nuint VirtualQueryEx(SafeProcessHandle process, nint address, out MemoryBasicInformation information, nuint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetProcessTimes(SafeProcessHandle process, out long creationTime, out long exitTime, out long kernelTime, out long userTime);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWow64Process2(SafeProcessHandle process, out ushort processMachine, out ushort nativeMachine);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "Module32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool Module32First(SafeFileHandle snapshot, ref ModuleEntry32W entry);

    [LibraryImport("kernel32.dll", EntryPoint = "Module32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool Module32Next(SafeFileHandle snapshot, ref ModuleEntry32W entry);

    /// <summary>The pseudo-handle of the current process (constant -1; never needs closing).</summary>
    [LibraryImport("kernel32.dll")]
    internal static partial nint GetCurrentProcess();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool OpenProcessToken(nint process, uint desiredAccess, out SafeAccessTokenHandle token);

    [LibraryImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool LookupPrivilegeValue(string? systemName, string name, out Luid luid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AdjustTokenPrivileges(
        SafeAccessTokenHandle token,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        in TokenPrivileges newState,
        uint bufferLength,
        nint previousState,
        nint returnLength);
}
