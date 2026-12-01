using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Interop;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.WindowsIntegration.Configuration;
using LineageClassicHunter.WindowsIntegration.Native;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.WindowsIntegration.Tests;

/// <summary>
/// Integration tests against the real operating system, using this test process and a window
/// it creates itself as the "game". No other process is inspected.
/// </summary>
public sealed class NativeIntegrationTests
{
    [Fact]
    public void ProcessApi_FindsCurrentProcessByName()
    {
        using var current = Process.GetCurrentProcess();

        var entries = new NativeProcessApi().GetProcessesByName(current.ProcessName);

        Assert.Contains(entries, e => e.ProcessId == current.Id && e.SessionId == current.SessionId);
    }

    [Fact]
    public void ProcessApi_QueriesCurrentProcessDetails_WithLimitedAccess()
    {
        using var current = Process.GetCurrentProcess();

        var details = new NativeProcessApi().QueryDetails(current.Id);

        Assert.NotNull(details);
        Assert.False(details.IsRestricted);
        Assert.Equal(Environment.ProcessPath, details.ExecutablePath, ignoreCase: true);
        Assert.Equal(Environment.Is64BitProcess ? ProcessBitness.Bit64 : ProcessBitness.Bit32, details.Bitness);
        Assert.NotNull(details.StartTime);
        Assert.True((details.StartTime.Value - new DateTimeOffset(current.StartTime)).Duration() < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void ProcessApi_ExitedProcess_ReturnsNull()
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit();

        Assert.Null(new NativeProcessApi().QueryDetails(process.Id));
    }

    [Fact]
    public void ProcessMonitor_IdentifiesCurrentProcess_EndToEnd()
    {
        var settings = Options.Create(new WindowsIntegrationSettings
        {
            GameProcessNames = [Path.GetFileName(Environment.ProcessPath!)],
        });
        var monitor = new ProcessMonitor(new NativeProcessApi(), settings, NullLogger<ProcessMonitor>.Instance);

        var snapshot = monitor.Refresh();

        Assert.Contains(snapshot.Candidates, c => c.ProcessId == Environment.ProcessId);
    }

    [Fact]
    public void WindowApi_DescribesRealWindow_AndTrackerFindsIt()
    {
        RunOnStaThread(() =>
        {
            var title = "LCH-Test-" + Guid.NewGuid().ToString("N");
            var window = new Window
            {
                Title = title,
                Width = 320,
                Height = 240,
                Left = 50,
                Top = 50,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                // ShowInTaskbar must stay true: WPF implements "false" by giving the window a hidden owner,
                // and owned windows (dialogs/popups) are deliberately not treated as the main game window.
            };
            window.Show();
            var handle = new WindowInteropHelper(window).Handle;
            var api = new NativeWindowApi();

            try
            {
                Assert.Contains(handle, api.GetTopLevelWindows(Environment.ProcessId));

                var info = api.GetWindowInfo(handle);
                Assert.NotNull(info);
                Assert.Equal(title, info.Title);
                Assert.Equal(Environment.ProcessId, info.ProcessId);
                Assert.StartsWith("HwndWrapper", info.ClassName, StringComparison.Ordinal);
                Assert.True(info.IsVisible);
                Assert.False(info.IsMinimized);
                Assert.False(info.HasOwner);
                Assert.False(info.IsHung);
                Assert.False(info.WindowBounds.IsEmpty);
                Assert.True(info.ClientBounds.Width <= info.WindowBounds.Width);
                Assert.True(info.Dpi >= 96);

                // End to end: the tracker finds this window for this process using the title filter.
                var processMonitor = new FakeRunningProcessMonitor(Environment.ProcessId);
                var tracker = new WindowTracker(
                    api,
                    processMonitor,
                    Options.Create(new WindowsIntegrationSettings { WindowTitleContains = title }),
                    NullLogger<WindowTracker>.Instance);
                var snapshot = tracker.Refresh();
                Assert.Equal(GameWindowStatus.Available, snapshot.Status);
                Assert.Equal(handle, snapshot.Window!.Handle);

                window.WindowState = WindowState.Minimized;
                Assert.True(api.GetWindowInfo(handle)!.IsMinimized);
                Assert.Equal(GameWindowState.Minimized, tracker.Refresh().Window!.State);
            }
            finally
            {
                window.Close();
            }

            Assert.Null(api.GetWindowInfo(handle));
        });
    }

    [Fact]
    public void ProcessApi_GetProcessName_ReturnsNameOrNullAfterExit()
    {
        using var current = Process.GetCurrentProcess();
        using var exited = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true, UseShellExecute = false })!;
        exited.WaitForExit();

        var api = new NativeProcessApi();

        Assert.Equal(current.ProcessName, api.GetProcessName(current.Id));
        Assert.Null(api.GetProcessName(exited.Id));
    }

    [Fact]
    public void WindowCandidateProvider_ListsARealWindow_ButNotItsOwnProcessByDefault()
    {
        RunOnStaThread(() =>
        {
            var title = "LCH-Candidate-" + Guid.NewGuid().ToString("N");
            var window = new Window { Title = title, Width = 200, Height = 120, ShowActivated = false };
            window.Show();
            try
            {
                using var current = Process.GetCurrentProcess();
                var api = new NativeWindowApi();
                Assert.Contains(new WindowInteropHelper(window).Handle, api.GetAllTopLevelWindows());

                // Pretend to be another process so this test's own window is eligible.
                var asOther = new WindowCandidateProvider(api, new NativeProcessApi(), NullLogger<WindowCandidateProvider>.Instance, ownProcessId: -1);
                var candidate = Assert.Single(asOther.GetCandidates(), c => c.Title == title);
                Assert.Equal(Environment.ProcessId, candidate.ProcessId);
                Assert.Equal(current.ProcessName, candidate.ProcessName);
                Assert.StartsWith("HwndWrapper", candidate.ClassName, StringComparison.Ordinal);

                var asSelf = new WindowCandidateProvider(api, new NativeProcessApi(), NullLogger<WindowCandidateProvider>.Instance);
                Assert.DoesNotContain(asSelf.GetCandidates(), c => c.ProcessId == Environment.ProcessId);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private sealed class FakeRunningProcessMonitor(int processId) : IProcessMonitor
    {
        public GameProcessSnapshot Current { get; } = new(
            GameProcessStatus.Running,
            new GameProcessInfo(processId, "self", 1, null, null, ProcessBitness.Unknown, false, null),
            [],
            null);

        public event EventHandler<GameProcessChangedEventArgs>? Changed
        {
            add { }
            remove { }
        }

        public GameProcessSnapshot Refresh() => Current;

        public bool SelectProcess(int id) => false;

        public void ClearSelection()
        {
        }
    }
}
