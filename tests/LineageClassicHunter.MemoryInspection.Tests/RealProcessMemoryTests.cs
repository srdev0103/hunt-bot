using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.MemoryInspection.Configuration;
using LineageClassicHunter.MemoryInspection.Reading;
using LineageClassicHunter.MemoryInspection.Scanning;
using LineageClassicHunter.MemoryInspection.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection.Tests;

/// <summary>
/// End-to-end tests against real processes through ReadProcessMemory, VirtualQueryEx and Toolhelp32.
/// This test process plays the target: it places known data in pinned (non-moving) buffers, then inspects
/// itself through a separate OS handle exactly as it would inspect another process.
/// </summary>
public sealed unsafe class RealProcessMemoryTests : IDisposable
{
    private readonly WindowsProcessMemoryProvider _provider = new();
    private readonly IProcessMemory _self;
    private readonly byte[] _data = GC.AllocateArray<byte>(4096, pinned: true);
    private readonly ulong[] _holder = GC.AllocateArray<ulong>(4, pinned: true);

    public RealProcessMemoryTests()
    {
        var result = _provider.Open(Environment.ProcessId);
        Assert.Equal(MemoryOpenStatus.Opened, result.Status);
        _self = result.Memory!;
        Random.Shared.NextBytes(_data);
    }

    private ulong DataAddress => (ulong)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(_data));

    private ulong HolderAddress => (ulong)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(_holder));

    public void Dispose() => _self.Dispose();

    [Fact]
    public void Open_OwnProcess_ReportsBitnessModulesAndRegions()
    {
        Assert.Equal(ProcessBitness.Bit64, _self.Bitness);
        Assert.Equal(8, _self.PointerSize);
        Assert.True(_self.IsAlive);

        var modules = _self.GetModules();
        Assert.Contains(modules, m => m.Name.Equals("ntdll.dll", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(modules, m => m.Path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase));

        var region = Assert.Single(_self.GetRegions(), r => r.Contains(DataAddress));
        Assert.True(region.IsReadable);
        Assert.True(region.IsWritable);
        Assert.False(region.IsExecutable);
    }

    [Fact]
    public void Read_ReturnsTheSameBytesTheProcessHolds()
    {
        var buffer = new byte[_data.Length];

        var status = _self.Read(DataAddress, buffer, out var read);

        Assert.Equal(MemoryReadStatus.Success, status);
        Assert.Equal(_data.Length, read);
        Assert.Equal(_data, buffer);
    }

    [Fact]
    public void TypedReads_SeeLiveChanges()
    {
        BitConverter.TryWriteBytes(_data.AsSpan(8), 123456789L);
        Assert.True(_self.TryRead<long>(DataAddress + 8, out var before));

        BitConverter.TryWriteBytes(_data.AsSpan(8), -42L);
        Assert.True(_self.TryRead<long>(DataAddress + 8, out var after));

        Assert.Equal(123456789L, before);
        Assert.Equal(-42L, after);
    }

    [Fact]
    public void Read_NullAndKernelAddresses_AreUnreadable()
    {
        var buffer = new byte[8];

        Assert.Equal(MemoryReadStatus.Unreadable, _self.Read(0, buffer, out _));
        Assert.Equal(MemoryReadStatus.Unreadable, _self.Read(0xFFFF_8000_0000_0000, buffer, out _));
    }

    [Fact]
    public void Resolve_FollowsARealPointerChain()
    {
        _holder[1] = DataAddress; // holder[1] -> data; field at data+0x20.
        BitConverter.TryWriteBytes(_data.AsSpan(0x20), 31337);

        var resolution = _self.Resolve(PointerPath.Parse($"{HolderAddress + 8:X},20"));

        Assert.True(resolution.Succeeded, resolution.Error);
        Assert.Equal(DataAddress + 0x20, resolution.Address);
        Assert.True(_self.TryRead<int>(resolution.Address, out var value));
        Assert.Equal(31337, value);
    }

    [Fact]
    public void Resolve_ModuleRelativeBase_UsesRealModuleBase()
    {
        var ntdll = _self.GetModules().First(m => m.Name.Equals("ntdll.dll", StringComparison.OrdinalIgnoreCase));

        var resolution = _self.Resolve(PointerPath.Parse("ntdll.dll+0"));

        Assert.Equal(ntdll.BaseAddress, resolution.Address);
        Assert.True(_self.TryRead<ushort>(resolution.Address, out var magic));
        Assert.Equal(0x5A4D, magic); // "MZ": every PE image starts with the DOS header.
    }

    [Fact]
    public void Scanner_FindsAndNarrowsALiveValue()
    {
        var scanner = new MemoryScanner();
        var marker = Random.Shared.NextInt64(1L << 40, long.MaxValue);
        BitConverter.TryWriteBytes(_data.AsSpan(0x100), marker);

        var first = scanner.FirstScan(_self, ScanValueType.Int64, marker, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains(DataAddress + 0x100, first.Addresses);

        BitConverter.TryWriteBytes(_data.AsSpan(0x100), marker - 1);
        var decreased = scanner.NextScan(_self, first, ScanComparison.Decreased, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(DataAddress + 0x100, decreased.Addresses);
        Assert.True(decreased.Count <= first.Count);
    }

    [Fact]
    public void Scanner_FindsASignature()
    {
        var signature = _data.AsSpan(0x200, 16).ToArray();
        var text = string.Join(' ', signature.Select((b, i) => i is 3 or 7 ? "??" : b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));

        var matches = new MemoryScanner().FindPattern(_self, BytePattern.Parse(text), maxResults: 1000, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(DataAddress + 0x200, matches);
    }

    [Fact]
    public void Scanner_FindsPointersToAStructure()
    {
        _holder[2] = DataAddress;

        var candidates = new MemoryScanner().FindPointersTo(_self, DataAddress + 0x40, maxOffset: 0x100, maxResults: 10_000, cancellationToken: TestContext.Current.CancellationToken);

        var match = Assert.Single(candidates, c => c.Address == HolderAddress + 16);
        Assert.Equal(0x40, match.Offset);
    }

    [Fact]
    public void Inspector_ReadsConfiguredFieldsFromARealProcess()
    {
        BitConverter.TryWriteBytes(_data.AsSpan(0x300), 4321);
        var monitor = new FakeProcessMonitor();
        monitor.SetRunning(Environment.ProcessId);
        var settings = Options.Create(new MemoryInspectionSettings
        {
            Fields = [new MemoryFieldDefinition { Name = "Value", Path = $"{DataAddress + 0x300:X}", Type = MemoryValueType.Int32, Min = 0, Max = 10_000 }],
        });
        using var inspector = new MemoryInspector(monitor, _provider, new MemoryDataReader(settings), settings, TimeProvider.System, NullLogger<MemoryInspector>.Instance);

        var snapshot = inspector.Refresh();

        Assert.Equal(MemoryInspectionStatus.Attached, snapshot.Status);
        Assert.Equal(4321, snapshot.Find("Value")!.Value);
        Assert.True(snapshot.Find("Value")!.IsValid);
    }

    [Fact]
    public void Collection_ReadsARealPointerTableOfStructures()
    {
        // Three "monster" structs of 0x40 bytes inside _data, and a pointer table in _holder (slot 3 = count).
        for (var i = 0; i < 3; i++)
        {
            var offset = 0x400 + (i * 0x40);
            BitConverter.TryWriteBytes(_data.AsSpan(offset), 500 + i);                 // +0x00 Id
            BitConverter.TryWriteBytes(_data.AsSpan(offset + 0x10), 32_800.5f + i);     // +0x10 X
            BitConverter.TryWriteBytes(_data.AsSpan(offset + 0x14), 32_700.25f - i);    // +0x14 Y
            _holder[i] = DataAddress + (ulong)offset;
        }

        _holder[3] = 3;
        var settings = Options.Create(new MemoryInspectionSettings
        {
            Collections =
            [
                new MemoryCollectionDefinition
                {
                    Name = "Monsters",
                    BasePath = $"{HolderAddress:X}",
                    CountPath = $"{HolderAddress + 24:X}",
                    CountType = MemoryValueType.Int64,
                    Fields =
                    [
                        new() { Name = "Id", Offset = "0", Type = MemoryValueType.Int32 },
                        new() { Name = "X", Offset = "10", Type = MemoryValueType.Float },
                        new() { Name = "Y", Offset = "14", Type = MemoryValueType.Float },
                    ],
                },
            ],
        });

        var reading = Assert.Single(new MemoryDataReader(settings).ReadCollections(_self));

        Assert.True(reading.IsValid, reading.Detail);
        Assert.Equal([500, 501, 502], reading.Items.Select(i => i.Find("Id")!.Value));
        Assert.Equal(32_802.5f, reading.Items[2].Find("X")!.Value);
        Assert.Equal(DataAddress + 0x440, reading.Items[1].Address);
    }

    [Fact]
    public void SeparateProcess_CanBeInspected_AndExitIsDetected()
    {
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/k") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true })!;
        try
        {
            var result = _provider.Open(child.Id);
            Assert.Equal(MemoryOpenStatus.Opened, result.Status);
            using var memory = result.Memory!;

            Assert.True(memory.IsAlive);

            // A just-started process is still being initialized by the loader: Toolhelp32 may fail
            // (ERROR_PARTIAL_COPY) or list only some modules. Poll as the inspector would on the next refresh.
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!memory.GetModules().Any(m => m.Name.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase)))
            {
                Assert.True(DateTime.UtcNow < deadline, "cmd.exe module never appeared.");
                Thread.Sleep(25);
            }
            Assert.True(memory.TryRead<ushort>(memory.Resolve(PointerPath.Parse("cmd.exe+0")).Address, out var magic));
            Assert.Equal(0x5A4D, magic);

            child.Kill();
            child.WaitForExit();
            Assert.False(memory.IsAlive);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill();
            }
        }
    }

    [Fact]
    public void Open_NonexistentProcess_IsProcessNotFound()
    {
        Assert.Equal(MemoryOpenStatus.ProcessNotFound, _provider.Open(0x7FFF_FFFC).Status);
    }

    [Theory]
    [InlineData(0x04u, MemoryProtection.Read | MemoryProtection.Write)]
    [InlineData(0x20u, MemoryProtection.Read | MemoryProtection.Execute)]
    [InlineData(0x104u, MemoryProtection.Read | MemoryProtection.Write | MemoryProtection.Guard)]
    [InlineData(0x01u, MemoryProtection.NoAccess)]
    [InlineData(0x08u, MemoryProtection.Read | MemoryProtection.Write | MemoryProtection.CopyOnWrite)]
    public void ProtectionFlags_AreMapped(uint win32, MemoryProtection expected)
    {
        Assert.Equal(expected, WindowsProcessMemory.MapProtection(win32));
    }
}
