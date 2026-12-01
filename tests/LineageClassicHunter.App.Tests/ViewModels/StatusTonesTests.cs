using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Tests.ViewModels;

public sealed class StatusTonesTests
{
    [Theory]
    [InlineData(ApplicationState.Created, StatusTone.Inactive)]
    [InlineData(ApplicationState.Starting, StatusTone.Warning)]
    [InlineData(ApplicationState.Running, StatusTone.Good)]
    [InlineData(ApplicationState.Stopping, StatusTone.Warning)]
    [InlineData(ApplicationState.Stopped, StatusTone.Inactive)]
    [InlineData(ApplicationState.Faulted, StatusTone.Error)]
    public void Application(ApplicationState state, StatusTone expected) =>
        Assert.Equal(expected, StatusTones.Of(state));

    [Theory]
    [InlineData(GameProcessStatus.Unknown, false, StatusTone.Inactive)]
    [InlineData(GameProcessStatus.NotConfigured, false, StatusTone.Warning)]
    [InlineData(GameProcessStatus.NotRunning, false, StatusTone.Inactive)]
    [InlineData(GameProcessStatus.SelectionRequired, false, StatusTone.Warning)]
    [InlineData(GameProcessStatus.Running, false, StatusTone.Good)]
    [InlineData(GameProcessStatus.Running, true, StatusTone.Warning)]
    [InlineData(GameProcessStatus.Error, false, StatusTone.Error)]
    public void GameProcess(GameProcessStatus status, bool restricted, StatusTone expected)
    {
        var process = status == GameProcessStatus.Running
            ? new GameProcessInfo(1, "game", 1, null, null, ProcessBitness.Bit64, restricted, null)
            : null;

        Assert.Equal(expected, StatusTones.Of(new GameProcessSnapshot(status, process, [], null)));
    }

    [Theory]
    [InlineData(GameWindowStatus.NoProcess, GameWindowState.Normal, true, StatusTone.Inactive)]
    [InlineData(GameWindowStatus.NotFound, GameWindowState.Normal, true, StatusTone.Warning)]
    [InlineData(GameWindowStatus.Available, GameWindowState.Normal, true, StatusTone.Good)]
    [InlineData(GameWindowStatus.Available, GameWindowState.Minimized, true, StatusTone.Warning)]
    [InlineData(GameWindowStatus.Available, GameWindowState.Normal, false, StatusTone.Warning)]
    [InlineData(GameWindowStatus.Error, GameWindowState.Normal, true, StatusTone.Error)]
    public void GameWindow(GameWindowStatus status, GameWindowState state, bool responding, StatusTone expected)
    {
        var bounds = new ScreenRectangle(0, 0, 800, 600);
        var window = status == GameWindowStatus.Available
            ? new GameWindowInfo(1, 1, "Game", "Cls", bounds, bounds, 96, state, true, false, responding)
            : null;

        Assert.Equal(expected, StatusTones.Of(new GameWindowSnapshot(status, window, null)));
    }

    [Theory]
    [InlineData(MemoryInspectionStatus.Disabled, StatusTone.Inactive)]
    [InlineData(MemoryInspectionStatus.NoProcess, StatusTone.Inactive)]
    [InlineData(MemoryInspectionStatus.Attached, StatusTone.Good)]
    [InlineData(MemoryInspectionStatus.AccessDenied, StatusTone.Error)]
    [InlineData(MemoryInspectionStatus.Unsupported, StatusTone.Error)]
    [InlineData(MemoryInspectionStatus.Error, StatusTone.Error)]
    public void Memory(MemoryInspectionStatus status, StatusTone expected) =>
        Assert.Equal(expected, StatusTones.Of(new MemoryInspectionSnapshot(status, 1, ProcessBitness.Bit64, [], null)));

    [Fact]
    public void Memory_WithInvalidFields_IsAWarning()
    {
        var fields = new[]
        {
            new MemoryFieldReading("Player.Hp", MemoryValueType.Int32, 0x1000, 100, MemoryFieldStatus.Valid, null),
            new MemoryFieldReading("Player.X", MemoryValueType.Int32, null, null, MemoryFieldStatus.Unresolved, "unreadable"),
        };

        Assert.Equal(StatusTone.Warning, StatusTones.Of(new MemoryInspectionSnapshot(MemoryInspectionStatus.Attached, 1, ProcessBitness.Bit64, fields, null)));
    }

    [Theory]
    [InlineData(0, GameStateStatus.Unavailable, StatusTone.Inactive)]
    [InlineData(0, GameStateStatus.Ready, StatusTone.Inactive)]
    [InlineData(1, GameStateStatus.Unavailable, StatusTone.Inactive)]
    [InlineData(1, GameStateStatus.Partial, StatusTone.Warning)]
    [InlineData(1, GameStateStatus.Ready, StatusTone.Good)]
    public void GameStateTone(long sequence, GameStateStatus status, StatusTone expected) =>
        Assert.Equal(expected, StatusTones.Of(GameState.Initial with { Sequence = sequence, Status = status }));

    [Theory]
    [InlineData(HuntingState.Idle, StatusTone.Inactive)]
    [InlineData(HuntingState.Searching, StatusTone.Good)]
    [InlineData(HuntingState.Targeting, StatusTone.Good)]
    [InlineData(HuntingState.Attacking, StatusTone.Good)]
    [InlineData(HuntingState.Recovery, StatusTone.Good)]
    [InlineData(HuntingState.Paused, StatusTone.Warning)]
    [InlineData(HuntingState.Error, StatusTone.Error)]
    [InlineData(HuntingState.Stopped, StatusTone.Inactive)]
    public void Hunting(HuntingState state, StatusTone expected) =>
        Assert.Equal(expected, StatusTones.Of(HuntingSnapshot.Initial with { State = state }));

    [Theory]
    [InlineData(AutomationStatus.Idle, StatusTone.Inactive)]
    [InlineData(AutomationStatus.Executing, StatusTone.Good)]
    [InlineData(AutomationStatus.WaitingForWindow, StatusTone.Warning)]
    [InlineData(AutomationStatus.Halted, StatusTone.Inactive)]
    [InlineData(AutomationStatus.Faulted, StatusTone.Error)]
    [InlineData(AutomationStatus.Disabled, StatusTone.Inactive)]
    public void Automation(AutomationStatus status, StatusTone expected) =>
        Assert.Equal(expected, StatusTones.Of(AutomationSnapshot.Initial with { Status = status }));
}
