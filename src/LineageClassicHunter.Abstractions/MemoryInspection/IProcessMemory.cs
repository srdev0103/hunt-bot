using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.Abstractions.MemoryInspection;

/// <summary>
/// A read-only memory session on one process. Obtained from <see cref="IProcessMemoryProvider"/>;
/// dispose it to close the process handle.
/// </summary>
public interface IProcessMemory : IDisposable
{
    int ProcessId { get; }

    ProcessBitness Bitness { get; }

    /// <summary>4 for 32-bit targets, 8 for 64-bit targets.</summary>
    int PointerSize { get; }

    /// <summary>False once the target process has exited.</summary>
    bool IsAlive { get; }

    /// <summary>Loaded modules (refreshes the cached module list).</summary>
    IReadOnlyList<MemoryModule> GetModules();

    /// <summary>Committed memory regions, in ascending address order.</summary>
    IReadOnlyList<MemoryRegion> GetRegions();

    /// <summary>Reads raw bytes. Never throws for unreadable addresses; inspect the status.</summary>
    MemoryReadStatus Read(ulong address, Span<byte> buffer, out int bytesRead);

    /// <summary>Reads an unmanaged value (little-endian, as laid out in the target).</summary>
    bool TryRead<T>(ulong address, out T value)
        where T : unmanaged;

    /// <summary>Reads a pointer of the target's width (4 or 8 bytes), zero-extended to 64 bits.</summary>
    bool TryReadPointer(ulong address, out ulong pointer);

    /// <summary>Resolves a pointer path, recording each hop.</summary>
    PointerResolution Resolve(PointerPath path);

    /// <summary>Formats an address as <c>Module+0xOffset</c> when it lies inside a module, otherwise <c>0xADDRESS</c>.</summary>
    string DescribeAddress(ulong address);
}

/// <summary>Outcome of <see cref="IProcessMemoryProvider.Open"/>.</summary>
public enum MemoryOpenStatus
{
    Opened = 0,
    ProcessNotFound,

    /// <summary>The OS refused read access (elevated or protected process). Never circumvented.</summary>
    AccessDenied,

    /// <summary>The target cannot be inspected by this build (e.g. a 64-bit target from a 32-bit inspector).</summary>
    Unsupported,
    Failed,
}

/// <summary>Result of opening a memory session.</summary>
public sealed record MemoryOpenResult(MemoryOpenStatus Status, IProcessMemory? Memory, string? Detail);

/// <summary>
/// Module 3 (Memory Inspection): opens read-only memory sessions using documented Windows APIs
/// (<c>OpenProcess</c> with <c>PROCESS_QUERY_INFORMATION | PROCESS_VM_READ</c>, <c>ReadProcessMemory</c>).
/// </summary>
public interface IProcessMemoryProvider
{
    MemoryOpenResult Open(int processId);
}
