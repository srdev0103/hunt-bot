using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.MemoryInspection.Scanning;
using LineageClassicHunter.MemoryInspection.Tests.Fakes;

namespace LineageClassicHunter.MemoryInspection.Tests;

public sealed class MemoryScannerTests
{
    private const ulong ModuleBase = 0x1_4000_0000;
    private const ulong HeapA = 0x2_0000_0000;
    private const ulong HeapB = 0x2_1000_0000;
    private const ulong ReadOnly = 0x2_2000_0000;

    private readonly MemoryScanner _scanner = new();
    private readonly SimulatedProcessMemory _memory = new SimulatedProcessMemory()
        .AddModule("Game.exe", ModuleBase, 0x2000)
        .AddRegion(HeapA, 0x1000)
        .AddRegion(HeapB, 0x1000)
        .AddRegion(ReadOnly, 0x1000, MemoryProtection.Read);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private MemoryScanResult First(ScanValueType type, ScanValue value, MemoryScanOptions? options = null, CancellationToken? cancellationToken = null) =>
        _scanner.FirstScan(_memory, type, value, options, cancellationToken ?? Ct);

    private MemoryScanResult Next(MemoryScanResult previous, ScanComparison comparison, ScanValue? value = null) =>
        _scanner.NextScan(_memory, previous, comparison, value, null, Ct);

    [Fact]
    public void FirstScan_Int64_IsExactBeyondDoublePrecision()
    {
        // 2^53 + 1 cannot be represented by a double; the scan must still match it exactly and not its neighbour.
        const long big = (1L << 53) + 1;
        _memory.WriteInt64(HeapA + 0x10, big);
        _memory.WriteInt64(HeapA + 0x18, big - 1);

        Assert.Equal([HeapA + 0x10], First(ScanValueType.Int64, big).Addresses);
    }

    [Fact]
    public void IntegerScan_WithFractionalTarget_NeverMatchesEquality_ButOrdersCorrectly()
    {
        _memory.WriteInt32(HeapA + 0x10, 10);
        _memory.WriteInt32(HeapA + 0x20, 11);
        var all = First(ScanValueType.Int32, 10, new MemoryScanOptions { StartAddress = HeapA, EndAddress = HeapA + 0x14 });

        Assert.Empty(Next(all, ScanComparison.Equal, 10.5).Addresses);
        Assert.Equal([HeapA + 0x10], Next(all, ScanComparison.LessThan, 10.5).Addresses);
    }

    [Theory]
    [InlineData("42", 42L, 42.0)]
    [InlineData("-7", -7L, -7.0)]
    [InlineData("9007199254740993", 9007199254740993L, 9007199254740992.0)]
    [InlineData("32.5", null, 32.5)]
    public void ScanValue_TryParse_KeepsIntegersExact(string text, long? integer, double number)
    {
        Assert.True(ScanValue.TryParse(text, out var value));
        Assert.Equal(integer, value.Integer);
        Assert.Equal(number, value.Number);
    }

    private IReadOnlyList<ulong> Pattern(BytePattern pattern, string? moduleName = null, int maxResults = 100) =>
        _scanner.FindPattern(_memory, pattern, moduleName, null, maxResults, Ct);

    private IReadOnlyList<PointerCandidate> Pointers(ulong target, int maxOffset = 0x1000, bool staticOnly = false) =>
        _scanner.FindPointersTo(_memory, target, maxOffset, staticOnly, 1000, Ct);

    [Fact]
    public void FirstScan_FindsAlignedMatchesAcrossRegions_SkippingReadOnlyByDefault()
    {
        _memory.WriteInt32(HeapA + 0x10, 850);
        _memory.WriteInt32(HeapB + 0x20, 850);
        _memory.WriteInt32(ReadOnly + 0x30, 850);
        _memory.WriteInt32(HeapA + 0x41, 850); // Unaligned: skipped when Aligned = true.

        var result = First(ScanValueType.Int32, 850);

        Assert.Equal([HeapA + 0x10, HeapB + 0x20], result.Addresses);
        Assert.False(result.IsTruncated);
    }

    [Fact]
    public void FirstScan_Options_IncludeReadOnly_AndUnaligned()
    {
        _memory.WriteInt32(ReadOnly + 0x30, 850);
        _memory.WriteInt32(HeapA + 0x41, 850);

        var result = First(ScanValueType.Int32, 850, new MemoryScanOptions { WritableOnly = false, Aligned = false });

        Assert.Contains(ReadOnly + 0x30, result.Addresses);
        Assert.Contains(HeapA + 0x41, result.Addresses);
    }

    [Fact]
    public void FirstScan_AddressWindow_LimitsTheScan()
    {
        _memory.WriteInt32(HeapA + 0x10, 7);
        _memory.WriteInt32(HeapB + 0x10, 7);

        var result = First(ScanValueType.Int32, 7, new MemoryScanOptions { StartAddress = HeapB, EndAddress = HeapB + 0x100 });

        Assert.Equal([HeapB + 0x10], result.Addresses);
    }

    [Fact]
    public void FirstScan_MaxResults_TruncatesTheResult()
    {
        // Zero-filled memory: every aligned slot matches 0.
        var result = First(ScanValueType.Int32, 0, new MemoryScanOptions { MaxResults = 10 });

        Assert.Equal(10, result.Count);
        Assert.True(result.IsTruncated);
    }

    [Fact]
    public void FirstScan_Float_UsesTolerance()
    {
        _memory.WriteFloat(HeapA + 0x10, 32.5f);
        _memory.WriteFloat(HeapA + 0x20, 32.50005f);
        _memory.WriteFloat(HeapA + 0x30, 33f);

        var result = First(ScanValueType.Float, 32.5, new MemoryScanOptions { FloatTolerance = 0.001 });

        Assert.Equal([HeapA + 0x10, HeapA + 0x20], result.Addresses);
    }

    [Theory]
    [InlineData(ScanValueType.Byte)]
    [InlineData(ScanValueType.Int16)]
    [InlineData(ScanValueType.Int64)]
    [InlineData(ScanValueType.Double)]
    public void FirstScan_SupportsAllValueTypes(ScanValueType type)
    {
        var address = HeapA + 0x40;
        switch (type)
        {
            case ScanValueType.Byte: _memory.Write(address, [123]); break;
            case ScanValueType.Int16: _memory.Write(address, BitConverter.GetBytes((short)123)); break;
            case ScanValueType.Int64: _memory.WriteInt64(address, 123); break;
            case ScanValueType.Double: _memory.WriteDouble(address, 123); break;
        }

        Assert.Contains(address, First(type, 123).Addresses);
    }

    [Fact]
    public void NextScan_NarrowsCandidates_LikeAHpHunt()
    {
        // Three addresses hold 850; only one is the real HP and drops when the player takes damage.
        var hp = HeapA + 0x10;
        _memory.WriteInt32(hp, 850);
        _memory.WriteInt32(HeapA + 0x80, 850);
        _memory.WriteInt32(HeapB + 0x40, 850);
        var first = First(ScanValueType.Int32, 850);
        Assert.Equal(3, first.Count);

        _memory.WriteInt32(hp, 790);
        _memory.WriteInt32(HeapB + 0x40, 999);

        var decreased = Next(first, ScanComparison.Decreased);
        Assert.Equal([hp], decreased.Addresses);

        var exact = Next(first, ScanComparison.Equal, 790);
        Assert.Equal([hp], exact.Addresses);
    }

    [Theory]
    [InlineData(ScanComparison.Changed, new[] { 1, 2 })]
    [InlineData(ScanComparison.Unchanged, new[] { 0 })]
    [InlineData(ScanComparison.Increased, new[] { 2 })]
    [InlineData(ScanComparison.Decreased, new[] { 1 })]
    public void NextScan_RelativeComparisons(ScanComparison comparison, int[] expectedIndexes)
    {
        ulong[] slots = [HeapA + 0x10, HeapA + 0x20, HeapA + 0x30];
        foreach (var slot in slots)
        {
            _memory.WriteInt32(slot, 100);
        }

        var first = First(ScanValueType.Int32, 100);
        _memory.WriteInt32(slots[1], 50);
        _memory.WriteInt32(slots[2], 150);

        var result = Next(first, comparison);

        Assert.Equal(expectedIndexes.Select(i => slots[i]), result.Addresses);
    }

    [Theory]
    [InlineData(ScanComparison.GreaterThan, 120, new[] { 2 })]
    [InlineData(ScanComparison.LessThan, 120, new[] { 0, 1 })]
    [InlineData(ScanComparison.NotEqual, 100, new[] { 1, 2 })]
    public void NextScan_ValueComparisons(ScanComparison comparison, double value, int[] expectedIndexes)
    {
        ulong[] slots = [HeapA + 0x10, HeapA + 0x20, HeapA + 0x30];
        foreach (var slot in slots)
        {
            _memory.WriteInt32(slot, 100);
        }

        var first = First(ScanValueType.Int32, 100);
        _memory.WriteInt32(slots[1], 50);
        _memory.WriteInt32(slots[2], 150);

        Assert.Equal(expectedIndexes.Select(i => slots[i]), Next(first, comparison, value).Addresses);
    }

    [Fact]
    public void NextScan_DropsCandidatesWhoseMemoryWasFreed()
    {
        _memory.WriteInt32(HeapA + 0x10, 5);
        _memory.WriteInt32(HeapB + 0x10, 5);
        var first = First(ScanValueType.Int32, 5);

        _memory.RemoveRegion(HeapB);

        Assert.Equal([HeapA + 0x10], Next(first, ScanComparison.Unchanged).Addresses);
    }

    [Fact]
    public void NextScan_RequiresValueForValueComparisons()
    {
        var first = First(ScanValueType.Int32, 1);

        Assert.Throws<ArgumentException>(() => Next(first, ScanComparison.Equal));
    }

    [Fact]
    public void FirstScan_Cancellation_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => First(ScanValueType.Int32, 0, cancellationToken: cts.Token));
    }

    [Fact]
    public void FindPattern_FindsSignatureWithWildcards_InModuleOrEverywhere()
    {
        _memory.Write(ModuleBase + 0x500, [0x48, 0x8B, 0x05, 0x11, 0x22, 0x33, 0x44, 0xC3]);
        _memory.Write(HeapA + 0x100, [0x48, 0x8B, 0x05, 0x99, 0x99, 0x99, 0x99, 0xC3]);
        var pattern = BytePattern.Parse("48 8B 05 ?? ?? ?? ?? C3");

        Assert.Equal([ModuleBase + 0x500], Pattern(pattern, "Game.exe"));
        Assert.Equal([ModuleBase + 0x500, HeapA + 0x100], Pattern(pattern));
        Assert.Throws<ArgumentException>(() => Pattern(pattern, "Missing.dll"));
    }

    [Fact]
    public void FindPattern_RespectsMaxResults()
    {
        for (ulong i = 0; i < 5; i++)
        {
            _memory.Write(HeapA + (i * 0x10), [0xAB, 0xCD]);
        }

        Assert.Equal(3, Pattern(BytePattern.Parse("AB CD"), maxResults: 3).Count);
    }

    [Fact]
    public void FindPointersTo_FindsStaticAndHeapPointers_WithOffsets()
    {
        // Player struct at HeapA+0x200; HP field at +0x24. A static pointer in Game.exe and a heap pointer refer to it.
        var player = HeapA + 0x200;
        _memory.WritePointer(ModuleBase + 0x1F0, player);
        _memory.WritePointer(HeapB + 0x08, player);
        _memory.WritePointer(HeapB + 0x10, player + 0x5000); // Beyond the target: not a candidate.

        var candidates = Pointers(player + 0x24, maxOffset: 0x100);

        Assert.Equal(2, candidates.Count);
        var first = candidates[0];
        Assert.True(first.IsStatic);
        Assert.Equal("Game.exe", first.ModuleName);
        Assert.Equal(0x1F0UL, first.ModuleOffset);
        Assert.Equal(0x24, first.Offset);
        Assert.Equal(HeapB + 0x08, candidates[1].Address);

        var staticOnly = Pointers(player + 0x24, 0x100, staticOnly: true);
        Assert.Single(staticOnly);
    }
}
