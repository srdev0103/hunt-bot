using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Tests.ViewModels;

public sealed class GameStatusFormatterTests
{
    private static GameProcessInfo Process(bool restricted = false, ProcessBitness bitness = ProcessBitness.Bit32) =>
        new(1234, "GameClient", 1, DateTimeOffset.Now, null, bitness, restricted, restricted ? "Access denied" : null);

    private static GameWindowInfo Window(GameWindowState state = GameWindowState.Normal, bool foreground = false, bool responding = true) =>
        new(0x10, 1234, "Game", "GameClass", new ScreenRectangle(0, 0, 1040, 819), new ScreenRectangle(8, 31, 1024, 768), 96, state, true, foreground, responding);

    [Theory]
    [InlineData(GameProcessStatus.Unknown, "Checking…")]
    [InlineData(GameProcessStatus.NotConfigured, "Not configured")]
    [InlineData(GameProcessStatus.NotRunning, "Not running")]
    public void FormatProcess_SimpleStatuses(GameProcessStatus status, string expected)
    {
        Assert.Equal(expected, GameStatusFormatter.FormatProcess(new GameProcessSnapshot(status, null, [], null)));
    }

    [Fact]
    public void FormatProcess_Running_ShowsNamePidAndBitness()
    {
        var snapshot = new GameProcessSnapshot(GameProcessStatus.Running, Process(), [], null);

        Assert.Equal("GameClient · PID 1234 · 32-bit", GameStatusFormatter.FormatProcess(snapshot));
    }

    [Fact]
    public void FormatProcess_RestrictedProcess_SaysLimitedAccess()
    {
        var snapshot = new GameProcessSnapshot(GameProcessStatus.Running, Process(restricted: true, bitness: ProcessBitness.Unknown), [], null);

        Assert.Equal("GameClient · PID 1234 · bitness unknown · limited access", GameStatusFormatter.FormatProcess(snapshot));
    }

    [Fact]
    public void FormatProcess_SelectionRequired_And_Error()
    {
        Assert.Equal(
            "2 instances running – selection required",
            GameStatusFormatter.FormatProcess(new GameProcessSnapshot(GameProcessStatus.SelectionRequired, null, [Process(), Process()], null)));
        Assert.Equal(
            "Error: boom",
            GameStatusFormatter.FormatProcess(new GameProcessSnapshot(GameProcessStatus.Error, null, [], "boom")));
    }

    [Fact]
    public void FormatWindow_Available_ShowsClientAreaAndFlags()
    {
        Assert.Equal(
            "1024×768 at (8, 31)",
            GameStatusFormatter.FormatWindow(new GameWindowSnapshot(GameWindowStatus.Available, Window(), null)));
        Assert.Equal(
            "1024×768 at (8, 31) · active · not responding",
            GameStatusFormatter.FormatWindow(new GameWindowSnapshot(GameWindowStatus.Available, Window(foreground: true, responding: false), null)));
        Assert.Equal(
            "Minimized",
            GameStatusFormatter.FormatWindow(new GameWindowSnapshot(GameWindowStatus.Available, Window(GameWindowState.Minimized), null)));
    }

    [Fact]
    public void FormatMemory_AllStatuses()
    {
        MemoryInspectionSnapshot Snapshot(MemoryInspectionStatus status, params MemoryFieldReading[] fields) =>
            new(status, 1, ProcessBitness.Bit64, fields, "detail");
        var valid = new MemoryFieldReading("Hp", MemoryValueType.Int32, 0x10, 5, MemoryFieldStatus.Valid, null);
        var bad = valid with { Status = MemoryFieldStatus.Unresolved };

        Assert.Equal("Checking…", GameStatusFormatter.FormatMemory(MemoryInspectionSnapshot.Initial));
        Assert.Equal("Disabled", GameStatusFormatter.FormatMemory(Snapshot(MemoryInspectionStatus.Disabled)));
        Assert.Equal("—", GameStatusFormatter.FormatMemory(Snapshot(MemoryInspectionStatus.NoProcess)));
        Assert.Equal("Attached · no fields configured", GameStatusFormatter.FormatMemory(Snapshot(MemoryInspectionStatus.Attached)));
        Assert.Equal("Attached · 1/2 fields valid", GameStatusFormatter.FormatMemory(Snapshot(MemoryInspectionStatus.Attached, valid, bad)));
        Assert.Equal("Access denied", GameStatusFormatter.FormatMemory(Snapshot(MemoryInspectionStatus.AccessDenied)));
        Assert.Equal("Unsupported", GameStatusFormatter.FormatMemory(Snapshot(MemoryInspectionStatus.Unsupported)));
        Assert.Equal("Error: detail", GameStatusFormatter.FormatMemory(Snapshot(MemoryInspectionStatus.Error)));
    }

    [Theory]
    [InlineData(GameWindowStatus.Unknown, "Checking…")]
    [InlineData(GameWindowStatus.NoProcess, "—")]
    [InlineData(GameWindowStatus.NotFound, "Not found")]
    public void FormatWindow_SimpleStatuses(GameWindowStatus status, string expected)
    {
        Assert.Equal(expected, GameStatusFormatter.FormatWindow(new GameWindowSnapshot(status, null, null)));
    }
}
