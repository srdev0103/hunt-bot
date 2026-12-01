using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.MemoryInspection.Configuration;
using LineageClassicHunter.MemoryInspection.Reading;
using LineageClassicHunter.MemoryInspection.Tests.Fakes;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection.Tests;

public sealed class MemoryDataReaderTests
{
    private const ulong ModuleBase = 0x1_4000_0000;
    private const ulong Player = 0x2_0000_0100;

    private readonly SimulatedProcessMemory _memory;

    public MemoryDataReaderTests()
    {
        // A small "game": Game.exe+0x100 points to a player structure.
        _memory = new SimulatedProcessMemory().AddModule("Game.exe", ModuleBase, 0x1000).AddRegion(0x2_0000_0000, 0x1000);
        _memory.WritePointer(ModuleBase + 0x100, Player);
        _memory.WriteInt32(Player + 0x00, 850);          // HP
        _memory.WriteInt32(Player + 0x04, 1000);         // Max HP
        _memory.WriteFloat(Player + 0x08, 32.5f);        // X
        _memory.WriteUtf8(Player + 0x20, "Knight");      // Name
        _memory.WriteUtf16(Player + 0x40, "기사");        // Wide name
        _memory.WritePointer(Player + 0x60, 0x2_0000_0800);
        _memory.Write(Player + 0x70, [0xDE, 0xAD, 0xBE, 0xEF]);
    }

    private static MemoryDataReader Reader(params MemoryFieldDefinition[] fields) =>
        new(Options.Create(new MemoryInspectionSettings { Fields = [.. fields] }));

    private static MemoryFieldDefinition Field(string name, string path, MemoryValueType type, int length = 0, double? min = null, double? max = null) =>
        new() { Name = name, Path = path, Type = type, Length = length, Min = min, Max = max };

    [Fact]
    public void ReadFields_DecodesEveryType()
    {
        var reader = Reader(
            Field("Hp", "Game.exe+100,0", MemoryValueType.Int32),
            Field("X", "Game.exe+100,8", MemoryValueType.Float),
            Field("Name", "Game.exe+100,20", MemoryValueType.Utf8String, length: 16),
            Field("WideName", "Game.exe+100,40", MemoryValueType.Utf16String, length: 8),
            Field("Target", "Game.exe+100,60", MemoryValueType.Pointer),
            Field("Raw", "Game.exe+100,70", MemoryValueType.Bytes, length: 4),
            Field("HpLow", "Game.exe+100,0", MemoryValueType.UInt16));

        var readings = reader.ReadFields(_memory);

        Assert.All(readings, r => Assert.Equal(MemoryFieldStatus.Valid, r.Status));
        Assert.Equal(850, readings[0].Value);
        Assert.Equal(Player, readings[0].Address);
        Assert.Equal(32.5f, readings[1].Value);
        Assert.Equal("Knight", readings[2].Value);
        Assert.Equal("기사", readings[3].Value);
        Assert.Equal(0x2_0000_0800UL, readings[4].Value);
        Assert.Equal("DEADBEEF", readings[5].Value);
        Assert.Equal((ushort)850, readings[6].Value);
        Assert.Equal(["Hp", "X", "Name", "WideName", "Target", "Raw", "HpLow"], reader.FieldNames);
    }

    [Fact]
    public void ReadFields_OutOfRange_FlagsLikelyWrongLayout()
    {
        var reading = Assert.Single(Reader(Field("Hp", "Game.exe+100,0", MemoryValueType.Int32, min: 0, max: 500)).ReadFields(_memory));

        Assert.Equal(MemoryFieldStatus.OutOfRange, reading.Status);
        Assert.Equal(850, reading.Value);
        Assert.Contains("850", reading.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadFields_WithinRange_IsValid()
    {
        Assert.True(Assert.Single(Reader(Field("Hp", "Game.exe+100,0", MemoryValueType.Int32, min: 0, max: 1000)).ReadFields(_memory)).IsValid);
    }

    [Fact]
    public void ReadFields_BrokenChain_IsUnresolved()
    {
        var reading = Assert.Single(Reader(Field("Hp", "Game.exe+200,0", MemoryValueType.Int32)).ReadFields(_memory));

        Assert.Equal(MemoryFieldStatus.Unresolved, reading.Status);
        Assert.Null(reading.Address);
        Assert.Contains("Null pointer", reading.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadFields_UnreadableFinalAddress_IsReadFailed()
    {
        var reading = Assert.Single(Reader(Field("Far", "Game.exe+100,10000", MemoryValueType.Int32)).ReadFields(_memory));

        Assert.Equal(MemoryFieldStatus.ReadFailed, reading.Status);
        Assert.Equal(Player + 0x10000, reading.Address);
    }

    [Fact]
    public void ReadFields_NaNFloat_IsOutOfRange()
    {
        _memory.WriteFloat(Player + 0x08, float.NaN);

        Assert.Equal(MemoryFieldStatus.OutOfRange, Assert.Single(Reader(Field("X", "Game.exe+100,8", MemoryValueType.Float)).ReadFields(_memory)).Status);
    }

    [Fact]
    public void ReadFields_32BitTarget_UsesFourBytePointers()
    {
        var memory = new SimulatedProcessMemory(ProcessBitness.Bit32).AddModule("Game.exe", 0x40_0000, 0x1000).AddRegion(0x100_0000, 0x100);
        memory.WritePointer(0x40_0100, 0x100_0010);
        memory.WriteInt32(0x100_0014, 42);

        var reading = Assert.Single(Reader(Field("Hp", "Game.exe+100,4", MemoryValueType.Int32)).ReadFields(memory));

        Assert.Equal(42, reading.Value);
    }
}
