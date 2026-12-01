using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.WindowsIntegration.Configuration;
using LineageClassicHunter.WindowsIntegration.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.WindowsIntegration.Tests;

public sealed class ProcessMonitorTests
{
    private readonly FakeNativeProcessApi _api = new();

    private ProcessMonitor Create(params string[] processNames) =>
        new(_api, Options.Create(new WindowsIntegrationSettings { GameProcessNames = [.. processNames] }), NullLogger<ProcessMonitor>.Instance);

    [Fact]
    public void Initial_IsUnknown()
    {
        Assert.Equal(GameProcessStatus.Unknown, Create("Game").Current.Status);
    }

    [Fact]
    public void Refresh_WithoutConfiguredNames_IsNotConfigured_AndDoesNotEnumerate()
    {
        var monitor = Create();

        var snapshot = monitor.Refresh();

        Assert.Equal(GameProcessStatus.NotConfigured, snapshot.Status);
        Assert.Contains(nameof(WindowsIntegrationSettings.GameProcessNames), snapshot.Detail, StringComparison.Ordinal);
        Assert.Equal(0, _api.EnumerationCount);
    }

    [Fact]
    public void Refresh_NoMatchingProcess_IsNotRunning()
    {
        Assert.Equal(GameProcessStatus.NotRunning, Create("Game").Refresh().Status);
    }

    [Fact]
    public void Refresh_ConfiguredNames_AreNormalized()
    {
        Create(" Game.exe ", "game", "Other.EXE").Refresh();

        Assert.Equal(["Game", "Other"], _api.RequestedNames);
    }

    [Fact]
    public void Refresh_SingleProcess_IsSelectedAutomatically()
    {
        _api.Add("Game", 100, bitness: ProcessBitness.Bit32);

        var snapshot = Create("Game").Refresh();

        Assert.Equal(GameProcessStatus.Running, snapshot.Status);
        Assert.Equal(100, snapshot.Process!.ProcessId);
        Assert.Equal(ProcessBitness.Bit32, snapshot.Process.Bitness);
        Assert.Equal(@"C:\Games\Game.exe", snapshot.Process.ExecutablePath);
        Assert.False(snapshot.Process.IsInformationRestricted);
    }

    [Fact]
    public void Refresh_MultipleProcesses_RequiresSelection_WithDeterministicCandidateOrder()
    {
        _api.Add("Game", 300, startOffsetSeconds: 20);
        _api.Add("Game", 200, startOffsetSeconds: 10);
        _api.AddRestricted("Game", 100);

        var snapshot = Create("Game").Refresh();

        Assert.Equal(GameProcessStatus.SelectionRequired, snapshot.Status);
        Assert.Null(snapshot.Process);
        Assert.Equal([200, 300, 100], snapshot.Candidates.Select(c => c.ProcessId)); // Oldest first; unknown start time last.
    }

    [Fact]
    public void Refresh_SameProcessMatchedByTwoNames_IsListedOnce()
    {
        _api.Add("Game", 100);

        var snapshot = Create("Game", "GAME.exe").Refresh();

        Assert.Equal(GameProcessStatus.Running, snapshot.Status);
        Assert.Single(snapshot.Candidates);
    }

    [Fact]
    public void Refresh_ProcessExitingDuringQuery_IsIgnored()
    {
        _api.AddVanishing("Game", 100);

        Assert.Equal(GameProcessStatus.NotRunning, Create("Game").Refresh().Status);
    }

    [Fact]
    public void Refresh_RestrictedProcess_IsReportedNotHidden()
    {
        _api.AddRestricted("Game", 100, "Access denied");

        var snapshot = Create("Game").Refresh();

        Assert.Equal(GameProcessStatus.Running, snapshot.Status);
        Assert.True(snapshot.Process!.IsInformationRestricted);
        Assert.Equal("Access denied", snapshot.Process.RestrictionReason);
        Assert.Equal(ProcessBitness.Unknown, snapshot.Process.Bitness);
    }

    [Fact]
    public void SelectProcess_ValidCandidate_BecomesRunning_AndPersistsAcrossRefresh()
    {
        _api.Add("Game", 100, startOffsetSeconds: 1);
        _api.Add("Game", 200, startOffsetSeconds: 2);
        var monitor = Create("Game");
        monitor.Refresh();

        Assert.True(monitor.SelectProcess(200));
        Assert.Equal(200, monitor.Current.Process!.ProcessId);

        Assert.Equal(200, monitor.Refresh().Process!.ProcessId);
    }

    [Fact]
    public void SelectProcess_UnknownProcess_ReturnsFalse()
    {
        _api.Add("Game", 100);
        var monitor = Create("Game");
        monitor.Refresh();

        Assert.False(monitor.SelectProcess(999));
        Assert.Equal(100, monitor.Current.Process!.ProcessId);
    }

    [Fact]
    public void SelectedProcessExit_WithOthersRemaining_RequiresSelectionAgain()
    {
        _api.Add("Game", 100, 1);
        _api.Add("Game", 200, 2);
        _api.Add("Game", 300, 3);
        var monitor = Create("Game");
        monitor.Refresh();
        monitor.SelectProcess(200);

        _api.Remove(200);
        var snapshot = monitor.Refresh();

        Assert.Equal(GameProcessStatus.SelectionRequired, snapshot.Status);
    }

    [Fact]
    public void SelectedProcessExit_WithOneRemaining_AutoSelectsIt()
    {
        _api.Add("Game", 100, 1);
        _api.Add("Game", 200, 2);
        var monitor = Create("Game");
        monitor.Refresh();
        monitor.SelectProcess(200);

        _api.Remove(200);

        Assert.Equal(100, monitor.Refresh().Process!.ProcessId);
    }

    [Fact]
    public void ProcessIdReuse_IsTreatedAsANewProcess()
    {
        _api.Add("Game", 100, startOffsetSeconds: 0);
        var monitor = Create("Game");
        var first = monitor.Refresh().Process!;

        _api.Remove(100);
        _api.Add("Game", 100, startOffsetSeconds: 500); // Game restarted and Windows reused the ID.
        var second = monitor.Refresh().Process!;

        Assert.Equal(first.ProcessId, second.ProcessId);
        Assert.False(first.IsSameProcess(second));
    }

    [Fact]
    public void ProcessLifecycle_RaisesChangedForStartExitAndRestart()
    {
        var monitor = Create("Game");
        var statuses = new List<GameProcessStatus>();
        monitor.Changed += (_, e) => statuses.Add(e.Current.Status);

        monitor.Refresh();                 // NotRunning
        _api.Add("Game", 100);
        monitor.Refresh();                 // Running
        _api.Remove(100);
        monitor.Refresh();                 // NotRunning (exited)
        _api.Add("Game", 101, 60);
        monitor.Refresh();                 // Running (restarted)

        Assert.Equal(
            [GameProcessStatus.NotRunning, GameProcessStatus.Running, GameProcessStatus.NotRunning, GameProcessStatus.Running],
            statuses);
    }

    [Fact]
    public void Refresh_WithoutChange_DoesNotRaiseChanged()
    {
        _api.Add("Game", 100);
        var monitor = Create("Game");
        var count = 0;
        monitor.Changed += (_, _) => count++;

        monitor.Refresh();
        monitor.Refresh();
        monitor.Refresh();

        Assert.Equal(1, count);
    }

    [Fact]
    public void Refresh_ApiFailure_ReportsError_ThenRecovers()
    {
        _api.Add("Game", 100);
        _api.ThrowOnEnumerate = new InvalidOperationException("enumeration failed");
        var monitor = Create("Game");

        var failed = monitor.Refresh();
        Assert.Equal(GameProcessStatus.Error, failed.Status);
        Assert.Equal("enumeration failed", failed.Detail);

        _api.ThrowOnEnumerate = null;
        Assert.Equal(GameProcessStatus.Running, monitor.Refresh().Status);
    }

    [Fact]
    public void SubscriberException_DoesNotBreakRefresh_OrOtherSubscribers()
    {
        _api.Add("Game", 100);
        var monitor = Create("Game");
        GameProcessStatus? received = null;
        monitor.Changed += (_, _) => throw new InvalidOperationException("subscriber failure");
        monitor.Changed += (_, e) => received = e.Current.Status;

        var snapshot = monitor.Refresh();

        Assert.Equal(GameProcessStatus.Running, snapshot.Status);
        Assert.Equal(GameProcessStatus.Running, received);
    }

    [Fact]
    public void ClearSelection_ReEvaluates()
    {
        _api.Add("Game", 100, 1);
        _api.Add("Game", 200, 2);
        var monitor = Create("Game");
        monitor.Refresh();
        monitor.SelectProcess(100);

        monitor.ClearSelection();

        Assert.Equal(GameProcessStatus.SelectionRequired, monitor.Current.Status);
    }
}
