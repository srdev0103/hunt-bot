using LineageClassicHunter.WindowsIntegration.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace LineageClassicHunter.WindowsIntegration.Tests;

public sealed class WindowCandidateProviderTests
{
    private const int OwnProcessId = 999;

    private readonly FakeNativeWindowApi _windows = new();
    private readonly FakeNativeProcessApi _processes = new();

    private WindowCandidateProvider Create() =>
        new(_windows, _processes, NullLogger<WindowCandidateProvider>.Instance, OwnProcessId);

    [Fact]
    public void ListsOnlyVisibleUnownedTitledWindowsOfOtherProcesses()
    {
        _processes.Add("lineage", 10);
        _processes.Add("notepad", 20);
        _processes.Add("hunter", OwnProcessId);
        _windows.Add(10, 1, title: "Lineage Classic", className: "LineageWnd");
        _windows.Add(10, 2, title: "Hidden", visible: false);
        _windows.Add(10, 3, title: "Dialog", hasOwner: true);
        _windows.Add(10, 4, title: "Palette", toolWindow: true);
        _windows.Add(10, 5, title: "   ");
        _windows.Add(10, 6, title: "Zero", width: 0);
        _windows.Add(20, 7, title: "notes.txt - Notepad");
        _windows.Add(OwnProcessId, 8, title: "Lineage Classic Hunter");

        var candidates = Create().GetCandidates();

        Assert.Collection(
            candidates,
            c =>
            {
                Assert.Equal(("lineage", "Lineage Classic", "LineageWnd", 10), (c.ProcessName, c.Title, c.ClassName, c.ProcessId));
            },
            c => Assert.Equal(("notepad", 20), (c.ProcessName, c.ProcessId)));
    }

    [Fact]
    public void OrdersByProcessNameThenTitle_AndSkipsProcessesThatExited()
    {
        _processes.Add("zeta", 1);
        _processes.Add("Alpha", 2);
        _windows.Add(1, 10, title: "Z window");
        _windows.Add(2, 11, title: "b window");
        _windows.Add(2, 12, title: "A window");
        _windows.Add(3, 13, title: "Orphan"); // No process 3: it exited after its window was listed.

        var titles = Create().GetCandidates().Select(c => c.Title);

        Assert.Equal(["A window", "b window", "Z window"], titles);
    }

    [Fact]
    public void EnumerationFailure_ReturnsEmptyList()
    {
        _windows.ThrowOnEnumerate = new InvalidOperationException("boom");

        Assert.Empty(Create().GetCandidates());
    }
}
