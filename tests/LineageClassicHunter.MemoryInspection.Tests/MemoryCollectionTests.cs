using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.MemoryInspection.Configuration;
using LineageClassicHunter.MemoryInspection.Reading;
using LineageClassicHunter.MemoryInspection.Tests.Fakes;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection.Tests;

/// <summary>
/// Collection reading against a simulated monster list:
/// Game.exe+0x200 → manager; manager+0x10 → table of monster pointers; manager+0x18 = count.
/// Monster struct: +0x00 Id (u32), +0x10 X (f32), +0x14 Y (f32), +0x20 Hp (i32), +0x30 Name (utf8[16]).
/// </summary>
public sealed class MemoryCollectionTests
{
    private const ulong ModuleBase = 0x1_4000_0000;
    private const ulong Heap = 0x2_0000_0000;
    private const ulong Manager = Heap + 0x100;
    private const ulong Table = Heap + 0x200;
    private const ulong Monsters = Heap + 0x1000;
    private const int MonsterSize = 0x100;

    private readonly SimulatedProcessMemory _memory;

    public MemoryCollectionTests()
    {
        _memory = new SimulatedProcessMemory().AddModule("Game.exe", ModuleBase, 0x1000).AddRegion(Heap, 0x4000);
        _memory.WritePointer(ModuleBase + 0x200, Manager);
        _memory.WritePointer(Manager + 0x10, Table);
        _memory.WriteInt32(Manager + 0x18, 3);
        for (var i = 0; i < 3; i++)
        {
            AddMonster(i, id: 1000 + i, x: 32_800 + i, y: 32_810 - i, hp: 50 * (i + 1), name: $"Orc{i}");
        }
    }

    private void AddMonster(int slot, int id, float x, float y, int hp, string name)
    {
        var address = Monsters + (ulong)(slot * MonsterSize);
        _memory.WritePointer(Table + (ulong)(slot * 8), address);
        _memory.WriteInt32(address + 0x00, id);
        _memory.WriteFloat(address + 0x10, x);
        _memory.WriteFloat(address + 0x14, y);
        _memory.WriteInt32(address + 0x20, hp);
        _memory.WriteUtf8(address + 0x30, name);
    }

    private static List<MemoryCollectionFieldDefinition> MonsterFields(double? hpMax = null) =>
    [
        new() { Name = "Id", Offset = "0", Type = MemoryValueType.UInt32 },
        new() { Name = "X", Offset = "10", Type = MemoryValueType.Float },
        new() { Name = "Y", Offset = "0x14", Type = MemoryValueType.Float },
        new() { Name = "Hp", Offset = "20", Type = MemoryValueType.Int32, Min = 0, Max = hpMax },
        new() { Name = "Name", Offset = "30", Type = MemoryValueType.Utf8String, Length = 16 },
    ];

    private static MemoryCollectionDefinition MonsterList(Action<MemoryCollectionDefinition>? configure = null)
    {
        var definition = new MemoryCollectionDefinition
        {
            Name = "Monsters",
            BasePath = "Game.exe+200,10,0",
            CountPath = "Game.exe+200,18",
            Fields = MonsterFields(),
        };
        configure?.Invoke(definition);
        return definition;
    }

    private MemoryCollectionReading Read(MemoryCollectionDefinition definition, IProcessMemory? memory = null)
    {
        var settings = new MemoryInspectionSettings { Collections = [definition] };
        Assert.True(new MemoryInspectionSettingsValidator().Validate(null, settings).Succeeded);
        return Assert.Single(new MemoryDataReader(Options.Create(settings)).ReadCollections(memory ?? _memory));
    }

    [Fact]
    public void PointerArray_WithCount_ReadsEveryElement()
    {
        var reading = Read(MonsterList());

        Assert.True(reading.IsValid);
        Assert.Equal(Table, reading.BaseAddress);
        Assert.Equal(3, reading.DeclaredCount);
        Assert.Equal(3, reading.Items.Count);
        var second = reading.Items[1];
        Assert.Equal(Monsters + MonsterSize, second.Address);
        Assert.Equal(1001u, second.Find("Id")!.Value);
        Assert.Equal(32_801f, second.Find("x")!.Value);
        Assert.Equal(32_809f, second.Find("Y")!.Value);
        Assert.Equal(100, second.Find("Hp")!.Value);
        Assert.Equal("Orc1", second.Find("Name")!.Value);
        Assert.Equal(second.Address + 0x10, second.Find("X")!.Address);
    }

    [Fact]
    public void NullEntries_AreSkippedByDefault_OrCountedWhenConfigured()
    {
        _memory.WritePointer(Table + 8, 0); // Slot 1 is free.

        var skipping = Read(MonsterList());
        Assert.Equal([0, 2], skipping.Items.Select(i => i.Index));
        Assert.Equal(0, skipping.SkippedCount);

        var counting = Read(MonsterList(d => d.SkipNullEntries = false));
        Assert.Equal(1, counting.SkippedCount);
    }

    [Fact]
    public void WithoutCountPath_ReadsMaxCountEntries()
    {
        var reading = Read(MonsterList(d => { d.CountPath = null; d.MaxCount = 8; }));

        Assert.Equal(8, reading.DeclaredCount);
        Assert.Equal(3, reading.Items.Count); // Entries 3..7 are null (zero-filled).
    }

    [Fact]
    public void CountAboveMax_IsTruncated_WithExplanation()
    {
        _memory.WriteInt32(Manager + 0x18, 5000);

        var reading = Read(MonsterList(d => d.MaxCount = 2));

        Assert.True(reading.IsValid);
        Assert.Equal(2, reading.Items.Count);
        Assert.Contains("exceeds MaxCount", reading.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeCount_IsOutOfRange()
    {
        _memory.WriteInt32(Manager + 0x18, -1);

        var reading = Read(MonsterList());

        Assert.Equal(MemoryFieldStatus.OutOfRange, reading.Status);
        Assert.Empty(reading.Items);
    }

    [Fact]
    public void BrokenBasePath_IsUnresolved()
    {
        _memory.WritePointer(ModuleBase + 0x200, 0);

        var reading = Read(MonsterList());

        Assert.Equal(MemoryFieldStatus.Unresolved, reading.Status);
        Assert.Contains("Table", reading.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void UnreadableTable_IsReadFailed()
    {
        _memory.WritePointer(Manager + 0x10, 0xDEAD_0000);

        Assert.Equal(MemoryFieldStatus.ReadFailed, Read(MonsterList()).Status);
    }

    [Fact]
    public void UnreadableElement_IsSkipped_OthersStillRead()
    {
        _memory.WritePointer(Table + 8, 0xDEAD_0000);

        var reading = Read(MonsterList());

        Assert.Equal(2, reading.Items.Count);
        Assert.Equal(1, reading.SkippedCount);
        Assert.Contains("could not be read", reading.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void FieldValidation_AppliesPerElement()
    {
        var reading = Read(MonsterList(d => d.Fields = MonsterFields(hpMax: 120)));

        Assert.Equal(
            [MemoryFieldStatus.Valid, MemoryFieldStatus.Valid, MemoryFieldStatus.OutOfRange],
            reading.Items.Select(i => i.Find("Hp")!.Status));
        Assert.False(reading.Items[2].Find("Hp")!.IsValid);
    }

    [Fact]
    public void InlineLayout_ReadsStructuresFromTheTableItself()
    {
        // Monsters + 0 .. + 0x200: three 0x100-byte structures back to back, with no count.
        var reading = Read(new MemoryCollectionDefinition
        {
            Name = "Inline",
            Layout = MemoryCollectionLayout.Inline,
            BasePath = $"{Monsters:X}",
            MaxCount = 3,
            Stride = MonsterSize,
            Fields = MonsterFields(),
        });

        Assert.Equal([1000u, 1001u, 1002u], reading.Items.Select(i => i.Find("Id")!.Value));
        Assert.Equal(Monsters + (2 * MonsterSize), reading.Items[2].Address);
    }

    [Fact]
    public void PointerArray_On32BitTarget_UsesFourByteEntries()
    {
        var memory = new SimulatedProcessMemory(ProcessBitness.Bit32).AddRegion(0x100_0000, 0x1000);
        memory.WritePointer(0x100_0000, 0x100_0100);
        memory.WritePointer(0x100_0004, 0x100_0200);
        memory.WriteInt32(0x100_0100, 7);
        memory.WriteInt32(0x100_0200, 8);

        var reading = Read(
            new MemoryCollectionDefinition
            {
                Name = "M",
                BasePath = "1000000",
                MaxCount = 2,
                Fields = [new() { Name = "Id", Offset = "0", Type = MemoryValueType.Int32 }],
            },
            memory);

        Assert.Equal([7, 8], reading.Items.Select(i => i.Find("Id")!.Value));
    }

    [Fact]
    public void Inspector_PublishesCollections_AndRaisesChangedWhenAMonsterMoves()
    {
        var monitor = new FakeProcessMonitor();
        monitor.SetRunning(4242);
        var provider = new FakeProcessMemoryProvider { OnOpen = _ => new MemoryOpenResult(MemoryOpenStatus.Opened, _memory, null) };
        var settings = Options.Create(new MemoryInspectionSettings { Collections = [MonsterList()] });
        using var inspector = new MemoryInspector(monitor, provider, new MemoryDataReader(settings), settings, new ManualTimeProvider(), Microsoft.Extensions.Logging.Abstractions.NullLogger<MemoryInspector>.Instance);
        var events = 0;
        inspector.Changed += (_, _) => events++;

        var first = inspector.Refresh();
        inspector.Refresh();
        _memory.WriteFloat(Monsters + 0x10, 40_000f);
        var moved = inspector.Refresh();

        Assert.Equal(3, first.FindCollection("monsters")!.Items.Count);
        Assert.Equal(40_000f, moved.FindCollection("Monsters")!.Items[0].Find("X")!.Value);
        Assert.Equal(2, events);
        Assert.Null(first.Detail);
    }
}

public sealed class MemoryCollectionSettingsTests
{
    private readonly MemoryInspectionSettingsValidator _validator = new();

    private static MemoryCollectionDefinition Valid() => new()
    {
        Name = "Monsters",
        BasePath = "Game.exe+10,0",
        Fields = [new() { Name = "X", Offset = "10", Type = MemoryValueType.Float }],
    };

    private string Failures(MemoryCollectionDefinition collection) =>
        _validator.Validate(null, new MemoryInspectionSettings { Collections = [collection] }).FailureMessage ?? string.Empty;

    [Fact]
    public void ValidCollection_Passes()
    {
        Assert.True(_validator.Validate(null, new MemoryInspectionSettings { Collections = [Valid()] }).Succeeded);
    }

    [Theory]
    [InlineData("BasePath")]
    [InlineData("CountPath")]
    [InlineData("CountType")]
    [InlineData("MaxCount")]
    [InlineData("Inline stride")]
    [InlineData("Fields")]
    [InlineData("Offset")]
    [InlineData("Beyond stride")]
    public void InvalidCollections_AreRejected(string problem)
    {
        var collection = Valid();
        var expected = problem;
        switch (problem)
        {
            case "BasePath": collection.BasePath = "Game.exe+"; break;
            case "CountPath": collection.CountPath = "nope nope"; break;
            case "CountType": collection.CountType = MemoryValueType.Float; break;
            case "MaxCount": collection.MaxCount = 0; break;
            case "Inline stride": collection.Layout = MemoryCollectionLayout.Inline; expected = "Stride"; break;
            case "Fields": collection.Fields = []; break;
            case "Offset": collection.Fields[0].Offset = "10000"; break;
            case "Beyond stride":
                collection.Layout = MemoryCollectionLayout.Inline;
                collection.Stride = 0x10;
                expected = "beyond the Inline Stride";
                break;
        }

        Assert.Contains(expected, Failures(collection), StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateCollectionAndFieldNames_AreRejected()
    {
        var a = Valid();
        a.Fields.Add(new MemoryCollectionFieldDefinition { Name = "x", Offset = "14", Type = MemoryValueType.Float });
        var result = _validator.Validate(null, new MemoryInspectionSettings { Collections = [a, Valid()] });

        Assert.Equal(2, result.Failures!.Count(f => f.Contains("duplicated", StringComparison.Ordinal)));
    }
}
