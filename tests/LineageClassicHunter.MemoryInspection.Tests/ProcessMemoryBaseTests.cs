using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.MemoryInspection.Tests.Fakes;

namespace LineageClassicHunter.MemoryInspection.Tests;

public sealed class ProcessMemoryBaseTests
{
    private const ulong ModuleBase = 0x1_4000_0000;
    private const ulong Heap = 0x2_0000_0000;

    [Fact]
    public void TryRead_ReadsTypedValues_AndFailsOnUnmappedMemory()
    {
        var memory = new SimulatedProcessMemory().AddRegion(Heap, 0x100);
        memory.WriteInt32(Heap + 8, -1234);
        memory.WriteFloat(Heap + 12, 3.5f);

        Assert.True(memory.TryRead<int>(Heap + 8, out var i));
        Assert.Equal(-1234, i);
        Assert.True(memory.TryRead<float>(Heap + 12, out var f));
        Assert.Equal(3.5f, f);
        Assert.False(memory.TryRead<int>(0xDEAD_0000, out _));
        Assert.False(memory.TryRead<long>(Heap + 0xFC, out _)); // Crosses the region end: partial read.
    }

    [Theory]
    [InlineData(ProcessBitness.Bit32, 4)]
    [InlineData(ProcessBitness.Bit64, 8)]
    public void TryReadPointer_UsesTargetPointerWidth(ProcessBitness bitness, int expectedSize)
    {
        var memory = new SimulatedProcessMemory(bitness).AddRegion(Heap, 0x100);
        memory.WriteInt64(Heap, unchecked((long)0xAAAA_BBBB_1234_5678));

        Assert.Equal(expectedSize, memory.PointerSize);
        Assert.True(memory.TryReadPointer(Heap, out var pointer));
        Assert.Equal(expectedSize == 4 ? 0x1234_5678UL : 0xAAAA_BBBB_1234_5678UL, pointer);
    }

    [Fact]
    public void Resolve_FollowsMultiLevelChain_FromModuleBase()
    {
        // Game.exe+0x100 -> player object at Heap+0x40; player+0x10 -> stats at Heap+0x80; stats+0x4 = HP.
        var memory = new SimulatedProcessMemory().AddModule("Game.exe", ModuleBase, 0x1000).AddRegion(Heap, 0x1000);
        memory.WritePointer(ModuleBase + 0x100, Heap + 0x40);
        memory.WritePointer(Heap + 0x40 + 0x10, Heap + 0x80);
        memory.WriteInt32(Heap + 0x80 + 0x4, 777);

        var resolution = memory.Resolve(PointerPath.Parse("Game.exe+100,10,4"));

        Assert.True(resolution.Succeeded);
        Assert.Equal(Heap + 0x84, resolution.Address);
        Assert.Equal(2, resolution.Hops.Count);
        Assert.Equal(new PointerHop(ModuleBase + 0x100, Heap + 0x40, 0x10), resolution.Hops[0]);
        Assert.True(memory.TryRead<int>(resolution.Address, out var hp));
        Assert.Equal(777, hp);
    }

    [Fact]
    public void Resolve_ModuleNameWithoutExtension_AndCaseInsensitive()
    {
        var memory = new SimulatedProcessMemory().AddModule("Game.exe", ModuleBase, 0x1000);

        Assert.True(memory.Resolve(PointerPath.Parse("game+10")).Succeeded);
        Assert.Equal(ModuleBase + 0x10, memory.Resolve(PointerPath.Parse("GAME.EXE+10")).Address);
    }

    [Fact]
    public void Resolve_ReportsNullPointer_UnreadablePointer_AndMissingModule()
    {
        var memory = new SimulatedProcessMemory().AddModule("Game.exe", ModuleBase, 0x1000);
        memory.WritePointer(ModuleBase + 0x200, 0xDEAD_0000);

        var nullHop = memory.Resolve(PointerPath.Parse("Game.exe+100,10"));
        Assert.False(nullHop.Succeeded);
        Assert.Contains("Null pointer", nullHop.Error, StringComparison.Ordinal);

        var badHop = memory.Resolve(PointerPath.Parse("Game.exe+200,10,4"));
        Assert.False(badHop.Succeeded);
        Assert.Contains("Cannot read pointer at 0xDEAD0010", badHop.Error, StringComparison.Ordinal);
        Assert.Null(badHop.Hops[^1].Value);

        var missing = memory.Resolve(PointerPath.Parse("Other.dll+10"));
        Assert.False(missing.Succeeded);
        Assert.Contains("Other.dll", missing.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_NegativeOffset()
    {
        var memory = new SimulatedProcessMemory().AddModule("Game.exe", ModuleBase, 0x1000).AddRegion(Heap, 0x100);
        memory.WritePointer(ModuleBase, Heap + 0x20);

        Assert.Equal(Heap + 0x18, memory.Resolve(PointerPath.Parse("Game.exe+0,-8")).Address);
    }

    [Fact]
    public void DescribeAddress_UsesModuleRelativeFormInsideModules()
    {
        var memory = new SimulatedProcessMemory().AddModule("Game.exe", ModuleBase, 0x1000);

        Assert.Equal("Game.exe+0x1F0", memory.DescribeAddress(ModuleBase + 0x1F0));
        Assert.Equal("0x200000000", memory.DescribeAddress(Heap));
    }
}
