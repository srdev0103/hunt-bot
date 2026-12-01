using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.MemoryInspection.Native;
using Microsoft.Win32.SafeHandles;

namespace LineageClassicHunter.MemoryInspection;

/// <summary>
/// A read-only memory session on a real process, backed by ReadProcessMemory, VirtualQueryEx and Toolhelp32.
/// </summary>
internal sealed unsafe class WindowsProcessMemory : ProcessMemoryBase
{
    private const int ToolhelpRetries = 3;

    private readonly SafeProcessHandle _handle;

    public WindowsProcessMemory(SafeProcessHandle handle, int processId, ProcessBitness bitness)
        : base(processId, bitness)
    {
        _handle = handle;
    }

    public override bool IsAlive =>
        !_handle.IsClosed
        && NativeMethods.GetProcessTimes(_handle, out _, out var exitTime, out _, out _)
        && exitTime == 0;

    public override MemoryReadStatus Read(ulong address, Span<byte> buffer, out int bytesRead)
    {
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
        bytesRead = 0;

        if (buffer.IsEmpty)
        {
            return MemoryReadStatus.Success;
        }

        if (address == 0 || address > MaxUserAddress)
        {
            return MemoryReadStatus.Unreadable;
        }

        fixed (byte* pointer = buffer)
        {
            var ok = NativeMethods.ReadProcessMemory(_handle, (nint)(long)address, pointer, (nuint)buffer.Length, out var read);
            bytesRead = (int)read;
            if (ok)
            {
                return MemoryReadStatus.Success;
            }

            var error = Marshal.GetLastPInvokeError();
            return error switch
            {
                NativeMethods.ErrorPartialCopy => bytesRead > 0 ? MemoryReadStatus.Partial : MemoryReadStatus.Unreadable,
                NativeMethods.ErrorNoAccess => MemoryReadStatus.Unreadable,
                _ => IsAlive ? MemoryReadStatus.Failed : MemoryReadStatus.ProcessExited,
            };
        }
    }

    public override IReadOnlyList<MemoryRegion> GetRegions()
    {
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);

        var regions = new List<MemoryRegion>();
        var infoSize = (nuint)sizeof(NativeMethods.MemoryBasicInformation);
        ulong address = 0;

        while (address < MaxUserAddress)
        {
            if (NativeMethods.VirtualQueryEx(_handle, (nint)(long)address, out var info, infoSize) == 0)
            {
                break; // Past the last region (or the process exited).
            }

            var baseAddress = (ulong)info.BaseAddress;
            var size = (ulong)info.RegionSize;
            if (size == 0)
            {
                break;
            }

            if (info.State == NativeMethods.MemCommit)
            {
                regions.Add(new MemoryRegion(baseAddress, size, MapProtection(info.Protect), MapType(info.Type)));
            }

            var next = baseAddress + size;
            if (next <= address)
            {
                break;
            }

            address = next;
        }

        return regions;
    }

    public override void Dispose() => _handle.Dispose();

    protected override IReadOnlyList<MemoryModule> EnumerateModules()
    {
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);

        // SNAPMODULE32 additionally lists 32-bit modules of WOW64 processes.
        for (var attempt = 0; attempt < ToolhelpRetries; attempt++)
        {
            using var snapshot = NativeMethods.CreateToolhelp32Snapshot(
                NativeMethods.Th32csSnapModule | NativeMethods.Th32csSnapModule32, (uint)ProcessId);
            if (snapshot.IsInvalid)
            {
                if (Marshal.GetLastPInvokeError() == NativeMethods.ErrorBadLength)
                {
                    continue; // The module list changed during the snapshot; retry as documented.
                }

                return [];
            }

            var modules = new List<MemoryModule>();
            var entry = new NativeMethods.ModuleEntry32W { Size = (uint)sizeof(NativeMethods.ModuleEntry32W) };
            if (!NativeMethods.Module32First(snapshot, ref entry))
            {
                return [];
            }

            do
            {
                modules.Add(new MemoryModule(
                    new string((char*)entry.ModuleName),
                    new string((char*)entry.ExePath),
                    (ulong)entry.ModuleBaseAddress,
                    entry.ModuleBaseSize));
                entry.Size = (uint)sizeof(NativeMethods.ModuleEntry32W);
            }
            while (NativeMethods.Module32Next(snapshot, ref entry));

            return [.. modules.OrderBy(m => m.BaseAddress)];
        }

        return [];
    }

    internal static MemoryProtection MapProtection(uint protect)
    {
        if ((protect & NativeMethods.PageNoAccess) != 0)
        {
            return MemoryProtection.NoAccess;
        }

        var result = (protect & 0xFF) switch
        {
            NativeMethods.PageReadOnly => MemoryProtection.Read,
            NativeMethods.PageReadWrite => MemoryProtection.Read | MemoryProtection.Write,
            NativeMethods.PageWriteCopy => MemoryProtection.Read | MemoryProtection.Write | MemoryProtection.CopyOnWrite,
            NativeMethods.PageExecute => MemoryProtection.Execute,
            NativeMethods.PageExecuteRead => MemoryProtection.Read | MemoryProtection.Execute,
            NativeMethods.PageExecuteReadWrite => MemoryProtection.Read | MemoryProtection.Write | MemoryProtection.Execute,
            NativeMethods.PageExecuteWriteCopy => MemoryProtection.Read | MemoryProtection.Write | MemoryProtection.Execute | MemoryProtection.CopyOnWrite,
            _ => MemoryProtection.None,
        };

        return (protect & NativeMethods.PageGuard) != 0 ? result | MemoryProtection.Guard : result;
    }

    private static MemoryRegionType MapType(uint type) => type switch
    {
        NativeMethods.MemPrivate => MemoryRegionType.Private,
        NativeMethods.MemImage => MemoryRegionType.Image,
        NativeMethods.MemMapped => MemoryRegionType.Mapped,
        _ => MemoryRegionType.Unknown,
    };
}
