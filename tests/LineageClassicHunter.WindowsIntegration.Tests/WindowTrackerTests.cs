using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.WindowsIntegration.Configuration;
using LineageClassicHunter.WindowsIntegration.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.WindowsIntegration.Tests;

public sealed class WindowTrackerTests
{
    private const int GamePid = 100;

    private readonly FakeNativeWindowApi _api = new();
    private readonly FakeProcessMonitor _processMonitor = new();

    private WindowTracker Create(string? className = null, string? titleContains = null) =>
        new(
            _api,
            _processMonitor,
            Options.Create(new WindowsIntegrationSettings { WindowClassName = className, WindowTitleContains = titleContains }),
            NullLogger<WindowTracker>.Instance);

    [Fact]
    public void Refresh_WithoutRunningProcess_IsNoProcess()
    {
        Assert.Equal(GameWindowStatus.NoProcess, Create().Refresh().Status);
    }

    [Fact]
    public void Refresh_ProcessWithoutWindows_IsNotFound()
    {
        _processMonitor.SetRunning(GamePid);

        var snapshot = Create().Refresh();

        Assert.Equal(GameWindowStatus.NotFound, snapshot.Status);
        Assert.Contains("100", snapshot.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Refresh_FindsGameWindow_AndMapsProperties()
    {
        _processMonitor.SetRunning(GamePid);
        _api.Add(GamePid, 0x10, title: "Lineage", className: "GameClass", width: 1040, height: 819);
        _api.Foreground = 0x10;

        var snapshot = Create().Refresh();

        Assert.Equal(GameWindowStatus.Available, snapshot.Status);
        var window = snapshot.Window!;
        Assert.Equal(0x10, window.Handle);
        Assert.Equal(GamePid, window.ProcessId);
        Assert.Equal("Lineage", window.Title);
        Assert.Equal("GameClass", window.ClassName);
        Assert.Equal(1040, window.WindowBounds.Width);
        Assert.Equal(1024, window.ClientBounds.Width);
        Assert.Equal(GameWindowState.Normal, window.State);
        Assert.True(window.IsForeground);
        Assert.True(window.IsResponding);
    }

    [Fact]
    public void Refresh_IgnoresWindowsOfOtherProcesses()
    {
        _processMonitor.SetRunning(GamePid);
        _api.Add(999, 0x20);

        Assert.Equal(GameWindowStatus.NotFound, Create().Refresh().Status);
    }

    [Theory]
    [InlineData(false, false, false)] // invisible
    [InlineData(true, true, false)]   // owned (dialog/popup)
    [InlineData(true, false, true)]   // tool window
    public void Refresh_IgnoresNonMainWindows(bool visible, bool owned, bool tool)
    {
        _processMonitor.SetRunning(GamePid);
        _api.Add(GamePid, 0x30, visible: visible, hasOwner: owned, toolWindow: tool);

        Assert.Equal(GameWindowStatus.NotFound, Create().Refresh().Status);
    }

    [Fact]
    public void Refresh_PicksLargestCandidate()
    {
        _processMonitor.SetRunning(GamePid);
        _api.Add(GamePid, 0x40, width: 300, height: 200);
        _api.Add(GamePid, 0x41, width: 1280, height: 720);

        Assert.Equal(0x41, Create().Refresh().Window!.Handle);
    }

    [Fact]
    public void Refresh_KeepsTrackedWindow_WhileItRemainsValid()
    {
        _processMonitor.SetRunning(GamePid);
        _api.Add(GamePid, 0x50, width: 800, height: 600);
        var tracker = Create();
        tracker.Refresh();

        _api.Add(GamePid, 0x51, width: 1920, height: 1080); // A larger window appears later.

        Assert.Equal(0x50, tracker.Refresh().Window!.Handle);
    }

    [Fact]
    public void Refresh_AppliesClassNameAndTitleFilters()
    {
        _processMonitor.SetRunning(GamePid);
        _api.Add(GamePid, 0x60, title: "Launcher", className: "LauncherClass", width: 2000, height: 2000);
        _api.Add(GamePid, 0x61, title: "Lineage Classic - Server 1", className: "GameClass");

        Assert.Equal(0x61, Create(className: "gameclass").Refresh().Window!.Handle);
        Assert.Equal(0x61, Create(titleContains: "lineage classic").Refresh().Window!.Handle);
        Assert.Equal(GameWindowStatus.NotFound, Create(className: "Missing").Refresh().Status);
    }

    [Fact]
    public void Refresh_ReportsMinimizedMaximizedAndHungStates()
    {
        _processMonitor.SetRunning(GamePid);
        _api.Add(GamePid, 0x70, minimized: true, hung: true);
        var tracker = Create();

        var window = tracker.Refresh().Window!;
        Assert.Equal(GameWindowState.Minimized, window.State);
        Assert.False(window.IsResponding);

        _api.Update(0x70, w => w with { IsMinimized = false, IsMaximized = true, IsHung = false });
        window = tracker.Refresh().Window!;
        Assert.Equal(GameWindowState.Maximized, window.State);
        Assert.True(window.IsResponding);
    }

    [Fact]
    public void WindowMovesAndFocusChanges_RaiseChanged_OnlyWhenSomethingChanges()
    {
        _processMonitor.SetRunning(GamePid);
        _api.Add(GamePid, 0x80);
        var tracker = Create();
        var count = 0;
        tracker.Changed += (_, _) => count++;

        tracker.Refresh();
        tracker.Refresh();
        Assert.Equal(1, count);

        _api.Update(0x80, w => w with { WindowBounds = w.WindowBounds with { X = 500 } });
        tracker.Refresh();
        Assert.Equal(2, count);

        _api.Foreground = 0x80;
        tracker.Refresh();
        Assert.Equal(3, count);
    }

    [Fact]
    public void WindowClosed_ThenProcessExit_TransitionsNotFoundThenNoProcess()
    {
        _processMonitor.SetRunning(GamePid);
        _api.Add(GamePid, 0x90);
        var tracker = Create();
        tracker.Refresh();

        _api.Remove(0x90);
        Assert.Equal(GameWindowStatus.NotFound, tracker.Refresh().Status);

        _processMonitor.Current = new GameProcessSnapshot(GameProcessStatus.NotRunning, null, [], null);
        Assert.Equal(GameWindowStatus.NoProcess, tracker.Refresh().Status);
    }

    [Fact]
    public void Refresh_ApiFailure_ReportsError_ThenRecovers()
    {
        _processMonitor.SetRunning(GamePid);
        _api.Add(GamePid, 0xA0);
        _api.ThrowOnEnumerate = new InvalidOperationException("enum failed");
        var tracker = Create();

        Assert.Equal(GameWindowStatus.Error, tracker.Refresh().Status);

        _api.ThrowOnEnumerate = null;
        Assert.Equal(GameWindowStatus.Available, tracker.Refresh().Status);
    }
}
