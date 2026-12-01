using System.Buffers.Binary;
using System.Text;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.MemoryInspection.Tests.Fakes;

/// <summary>
/// Mock memory provider: an in-memory address space with regions and modules. It inherits the production
/// typed-read and pointer-resolution logic from <see cref="ProcessMemoryBase"/>, so only raw access is simulated.
/// </summary>
internal sealed class SimulatedProcessMemory : ProcessMemoryBase
{
    private readonly List<(MemoryRegion Region, byte[] Data)> _regions = [];
    private readonly List<MemoryModule> _modules = [];

    public SimulatedProcessMemory(ProcessBitness bitness = ProcessBitness.Bit64, int processId = 4242)
        : base(processId, bitness)
    {
    }

    public bool Alive { get; set; } = true;

    public bool Disposed { get; private set; }

    public int ReadCount { get; private set; }

    public override bool IsAlive => Alive && !Disposed;

    public SimulatedProcessMemory AddRegion(ulong baseAddress, int size, MemoryProtection protection = MemoryProtection.Read | MemoryProtection.Write, MemoryRegionType type = MemoryRegionType.Private)
    {
        _regions.Add((new MemoryRegion(baseAddress, (ulong)size, protection, type), new byte[size]));
        _regions.Sort((a, b) => a.Region.BaseAddress.CompareTo(b.Region.BaseAddress));
        return this;
    }

    /// <summary>Adds a module with one image region (read/write so tests can place static data in it).</summary>
    public SimulatedProcessMemory AddModule(string name, ulong baseAddress, int size)
    {
        _modules.Add(new MemoryModule(name, $@"C:\Game\{name}", baseAddress, (ulong)size));
        return AddRegion(baseAddress, size, MemoryProtection.Read | MemoryProtection.Write, MemoryRegionType.Image);
    }

    public void RemoveRegion(ulong baseAddress) => _regions.RemoveAll(r => r.Region.BaseAddress == baseAddress);

    public void Write(ulong address, ReadOnlySpan<byte> bytes)
    {
        var (region, data) = _regions.First(r => r.Region.Contains(address));
        bytes.CopyTo(data.AsSpan((int)(address - region.BaseAddress)));
    }

    public void WriteInt32(ulong address, int value) => Write(address, BitConverter.GetBytes(value));

    public void WriteInt64(ulong address, long value) => Write(address, BitConverter.GetBytes(value));

    public void WriteFloat(ulong address, float value) => Write(address, BitConverter.GetBytes(value));

    public void WriteDouble(ulong address, double value) => Write(address, BitConverter.GetBytes(value));

    public void WritePointer(ulong address, ulong pointer)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, pointer);
        Write(address, buffer[..PointerSize]);
    }

    public void WriteUtf8(ulong address, string text) => Write(address, [.. Encoding.UTF8.GetBytes(text), 0]);

    public void WriteUtf16(ulong address, string text) => Write(address, [.. Encoding.Unicode.GetBytes(text), 0, 0]);

    public override MemoryReadStatus Read(ulong address, Span<byte> buffer, out int bytesRead)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        ReadCount++;
        bytesRead = 0;
        if (!Alive)
        {
            return MemoryReadStatus.ProcessExited;
        }

        // Copy across contiguous readable regions, like ReadProcessMemory.
        var cursor = address;
        while (bytesRead < buffer.Length)
        {
            var match = _regions.FirstOrDefault(r => r.Region.Contains(cursor));
            if (match.Data is null || !match.Region.IsReadable)
            {
                break;
            }

            var offset = (int)(cursor - match.Region.BaseAddress);
            var count = Math.Min(buffer.Length - bytesRead, match.Data.Length - offset);
            match.Data.AsSpan(offset, count).CopyTo(buffer[bytesRead..]);
            bytesRead += count;
            cursor += (ulong)count;
        }

        return bytesRead == buffer.Length ? MemoryReadStatus.Success
            : bytesRead > 0 ? MemoryReadStatus.Partial
            : MemoryReadStatus.Unreadable;
    }

    public override IReadOnlyList<MemoryRegion> GetRegions() => [.. _regions.Select(r => r.Region)];

    public override void Dispose() => Disposed = true;

    protected override IReadOnlyList<MemoryModule> EnumerateModules() => [.. _modules];
}

/// <summary>Provider that hands out a configured result and counts calls.</summary>
internal sealed class FakeProcessMemoryProvider : IProcessMemoryProvider
{
    public Func<int, MemoryOpenResult> OnOpen { get; set; } =
        pid => new MemoryOpenResult(MemoryOpenStatus.Opened, new SimulatedProcessMemory(processId: pid), null);

    public int OpenCount { get; private set; }

    public List<IProcessMemory> Opened { get; } = [];

    public MemoryOpenResult Open(int processId)
    {
        OpenCount++;
        var result = OnOpen(processId);
        if (result.Memory is not null)
        {
            Opened.Add(result.Memory);
        }

        return result;
    }
}

internal sealed class FakeProcessMonitor : IProcessMonitor
{
    public GameProcessSnapshot Current { get; set; } = GameProcessSnapshot.Initial;

    public event EventHandler<GameProcessChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public void SetRunning(int processId, int startSeconds = 0) =>
        Current = new GameProcessSnapshot(
            GameProcessStatus.Running,
            new GameProcessInfo(processId, "Game", 1, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(startSeconds), null, ProcessBitness.Bit64, false, null),
            [],
            null);

    public void SetNotRunning() => Current = new GameProcessSnapshot(GameProcessStatus.NotRunning, null, [], null);

    public GameProcessSnapshot Refresh() => Current;

    public bool SelectProcess(int processId) => false;

    public void ClearSelection()
    {
    }
}

/// <summary>Manually advanced clock for retry-interval tests.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
