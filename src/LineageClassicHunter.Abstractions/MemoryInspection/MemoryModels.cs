namespace LineageClassicHunter.Abstractions.MemoryInspection;

/// <summary>Page protection of a memory region, simplified from the Win32 PAGE_* constants.</summary>
[Flags]
public enum MemoryProtection
{
    None = 0,
    Read = 1,
    Write = 2,
    Execute = 4,
    CopyOnWrite = 8,
    Guard = 16,
    NoAccess = 32,
}

/// <summary>How a region's memory was allocated (Win32 MEM_PRIVATE / MEM_IMAGE / MEM_MAPPED).</summary>
public enum MemoryRegionType
{
    Unknown = 0,

    /// <summary>Heap, stack, VirtualAlloc: where most dynamic game objects live.</summary>
    Private,

    /// <summary>Mapped from an EXE/DLL file: code and static (global) data.</summary>
    Image,

    /// <summary>Memory-mapped files and shared sections.</summary>
    Mapped,
}

/// <summary>A committed virtual memory region in the target process.</summary>
public sealed record MemoryRegion(ulong BaseAddress, ulong Size, MemoryProtection Protection, MemoryRegionType Type)
{
    public ulong EndAddress => BaseAddress + Size;

    public bool IsReadable =>
        Protection.HasFlag(MemoryProtection.Read)
        && !Protection.HasFlag(MemoryProtection.Guard)
        && !Protection.HasFlag(MemoryProtection.NoAccess);

    public bool IsWritable => IsReadable && Protection.HasFlag(MemoryProtection.Write);

    public bool IsExecutable => Protection.HasFlag(MemoryProtection.Execute);

    public bool Contains(ulong address) => address >= BaseAddress && address < EndAddress;
}

/// <summary>A module (EXE or DLL) loaded in the target process.</summary>
public sealed record MemoryModule(string Name, string Path, ulong BaseAddress, ulong Size)
{
    public ulong EndAddress => BaseAddress + Size;

    public bool Contains(ulong address) => address >= BaseAddress && address < EndAddress;
}

/// <summary>Outcome of a raw memory read.</summary>
public enum MemoryReadStatus
{
    /// <summary>All requested bytes were read.</summary>
    Success = 0,

    /// <summary>Only the leading part of the range was readable.</summary>
    Partial,

    /// <summary>The address is not mapped or not readable.</summary>
    Unreadable,

    /// <summary>The target process has exited.</summary>
    ProcessExited,

    /// <summary>Any other OS failure.</summary>
    Failed,
}

/// <summary>One dereference step while resolving a <see cref="PointerPath"/>.</summary>
/// <param name="Address">Address the pointer was read from.</param>
/// <param name="Value">Pointer value read there; <c>null</c> if the read failed.</param>
/// <param name="Offset">Offset added to <paramref name="Value"/> to get the next address.</param>
public sealed record PointerHop(ulong Address, ulong? Value, long Offset);

/// <summary>Result of resolving a <see cref="PointerPath"/>, including every hop (useful for debugging chains).</summary>
public sealed record PointerResolution(bool Succeeded, ulong Address, IReadOnlyList<PointerHop> Hops, string? Error)
{
    public bool Equals(PointerResolution? other) =>
        other is not null && Succeeded == other.Succeeded && Address == other.Address
        && Error == other.Error && Hops.SequenceEqual(other.Hops);

    public override int GetHashCode() => HashCode.Combine(Succeeded, Address, Error, Hops.Count);
}
