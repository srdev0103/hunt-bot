using System.Globalization;
using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.MemoryInspection;

/// <summary>
/// Shared logic for <see cref="IProcessMemory"/> implementations: typed reads, pointer reads,
/// pointer-path resolution and address description. Subclasses provide raw reads, regions and modules.
/// </summary>
internal abstract class ProcessMemoryBase : IProcessMemory
{
    private readonly Lock _moduleLock = new();
    private IReadOnlyList<MemoryModule>? _modules;

    protected ProcessMemoryBase(int processId, ProcessBitness bitness)
    {
        ProcessId = processId;
        Bitness = bitness;
        PointerSize = bitness == ProcessBitness.Bit32 ? 4 : 8;
    }

    public int ProcessId { get; }

    public ProcessBitness Bitness { get; }

    public int PointerSize { get; }

    /// <summary>Highest user-mode address for the target's bitness.</summary>
    protected ulong MaxUserAddress => Bitness == ProcessBitness.Bit32 ? 0xFFFF_FFFFUL : 0x7FFF_FFFF_FFFFUL;

    public abstract bool IsAlive { get; }

    public abstract MemoryReadStatus Read(ulong address, Span<byte> buffer, out int bytesRead);

    public abstract IReadOnlyList<MemoryRegion> GetRegions();

    public IReadOnlyList<MemoryModule> GetModules()
    {
        var modules = EnumerateModules();
        lock (_moduleLock)
        {
            _modules = modules;
        }

        return modules;
    }

    public unsafe bool TryRead<T>(ulong address, out T value)
        where T : unmanaged
    {
        Span<byte> buffer = stackalloc byte[sizeof(T)];
        if (Read(address, buffer, out var bytesRead) == MemoryReadStatus.Success && bytesRead == buffer.Length)
        {
            value = MemoryMarshal.Read<T>(buffer);
            return true;
        }

        value = default;
        return false;
    }

    public bool TryReadPointer(ulong address, out ulong pointer)
    {
        if (PointerSize == 4)
        {
            var ok = TryRead<uint>(address, out var pointer32);
            pointer = pointer32;
            return ok;
        }

        return TryRead(address, out pointer);
    }

    public PointerResolution Resolve(PointerPath path)
    {
        ArgumentNullException.ThrowIfNull(path);

        ulong address;
        if (path.ModuleName is not null)
        {
            var module = FindModule(path.ModuleName);
            if (module is null)
            {
                return new PointerResolution(false, 0, [], $"Module '{path.ModuleName}' is not loaded.");
            }

            address = module.BaseAddress + path.BaseOffset;
        }
        else
        {
            address = path.BaseOffset;
        }

        var hops = new List<PointerHop>(path.Offsets.Count);
        foreach (var offset in path.Offsets)
        {
            if (!TryReadPointer(address, out var pointer))
            {
                hops.Add(new PointerHop(address, null, offset));
                return new PointerResolution(false, 0, hops, Format($"Cannot read pointer at 0x{address:X} (hop {hops.Count})."));
            }

            hops.Add(new PointerHop(address, pointer, offset));
            if (pointer == 0)
            {
                return new PointerResolution(false, 0, hops, Format($"Null pointer at 0x{address:X} (hop {hops.Count})."));
            }

            address = unchecked(pointer + (ulong)offset);
        }

        return new PointerResolution(true, address, hops, null);
    }

    public string DescribeAddress(ulong address)
    {
        var module = FindModuleContaining(address);
        return module is null
            ? Format($"0x{address:X}")
            : Format($"{module.Name}+0x{address - module.BaseAddress:X}");
    }

    /// <summary>Module containing <paramref name="address"/>, using the cached module list.</summary>
    public MemoryModule? FindModuleContaining(ulong address) => CachedModules().FirstOrDefault(m => m.Contains(address));

    /// <summary>Finds a module by name (case-insensitive); refreshes the cache once on a miss (modules load late).</summary>
    public MemoryModule? FindModule(string name) =>
        CachedModules().FirstOrDefault(m => NameMatches(m, name))
        ?? GetModules().FirstOrDefault(m => NameMatches(m, name));

    public abstract void Dispose();

    protected abstract IReadOnlyList<MemoryModule> EnumerateModules();

    private IReadOnlyList<MemoryModule> CachedModules()
    {
        lock (_moduleLock)
        {
            if (_modules is not null)
            {
                return _modules;
            }
        }

        return GetModules();
    }

    private static bool NameMatches(MemoryModule module, string name) =>
        string.Equals(module.Name, name, StringComparison.OrdinalIgnoreCase)
        || string.Equals(Path.GetFileNameWithoutExtension(module.Name), name, StringComparison.OrdinalIgnoreCase);

    private static string Format(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
