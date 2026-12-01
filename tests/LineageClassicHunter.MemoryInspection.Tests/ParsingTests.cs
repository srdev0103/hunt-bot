using LineageClassicHunter.Abstractions.MemoryInspection;

namespace LineageClassicHunter.MemoryInspection.Tests;

public sealed class PointerPathTests
{
    [Fact]
    public void Parse_ModuleRelativePathWithOffsets()
    {
        var path = PointerPath.Parse("Game.exe+1A2B3C, 10, 0x4");

        Assert.Equal("Game.exe", path.ModuleName);
        Assert.Equal(0x1A2B3CUL, path.BaseOffset);
        Assert.Equal([0x10L, 0x4L], path.Offsets);
    }

    [Fact]
    public void Parse_AbsoluteAddress_WithoutOffsets()
    {
        var path = PointerPath.Parse("0x7FF6A0001000");

        Assert.Null(path.ModuleName);
        Assert.Equal(0x7FF6A0001000UL, path.BaseOffset);
        Assert.Empty(path.Offsets);
    }

    [Fact]
    public void Parse_QuotedModule_AndNegativeOffset()
    {
        var path = PointerPath.Parse("\"My Game.exe\"+100,-8");

        Assert.Equal("My Game.exe", path.ModuleName);
        Assert.Equal([-8L], path.Offsets);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Game.exe+")]
    [InlineData("+10")]
    [InlineData("Game.exe+XYZ")]
    [InlineData("Game.exe+10,,4")]
    [InlineData("Game.exe+10,G")]
    [InlineData("0x")]
    public void TryParse_RejectsInvalidText(string text)
    {
        Assert.False(PointerPath.TryParse(text, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void ToString_RoundTrips()
    {
        var path = PointerPath.Parse("Game.exe+1A2B3C,10,-8");

        Assert.Equal("Game.exe+0x1A2B3C, 0x10, -0x8", path.ToString());
        Assert.Equal(path, PointerPath.Parse(path.ToString()));
    }
}

public sealed class BytePatternTests
{
    [Fact]
    public void Parse_WithWildcards()
    {
        var pattern = BytePattern.Parse("48 8B ?? 05 ?");

        Assert.Equal(5, pattern.Length);
        Assert.Equal([true, true, false, true, false], pattern.Mask);
        Assert.Equal("48 8B ?? 05 ??", pattern.ToString());
    }

    [Fact]
    public void Matches_IgnoresWildcardBytes()
    {
        var pattern = BytePattern.Parse("AA ?? CC");

        Assert.True(pattern.Matches([0xAA, 0x12, 0xCC, 0xFF]));
        Assert.False(pattern.Matches([0xAA, 0x12, 0xCD]));
        Assert.False(pattern.Matches([0xAA, 0x12]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?? ??")]
    [InlineData("4")]
    [InlineData("GG")]
    [InlineData("123")]
    public void TryParse_RejectsInvalidPatterns(string text)
    {
        Assert.False(BytePattern.TryParse(text, out _, out _));
    }
}
