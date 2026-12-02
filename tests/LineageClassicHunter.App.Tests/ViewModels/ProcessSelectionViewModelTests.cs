using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Tests.Fakes;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Tests.ViewModels;

public sealed class ProcessSelectionViewModelTests
{
    private static readonly DateTimeOffset Started = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeProcessMonitor _processes = new();
    private readonly FakeWindowCandidates _windows = new();
    private readonly FakeHuntingEngine _hunting = new();

    private ProcessSelectionViewModel Create() => new(_processes, _windows, _hunting, new ImmediateUiDispatcher());

    private static GameProcessInfo Instance(int pid, bool restricted = false) =>
        new(pid, "lineage", 1, restricted ? null : Started.AddMinutes(pid), null, ProcessBitness.Bit64, restricted, restricted ? "Access denied" : null);

    private void SelectionRequired(params GameProcessInfo[] candidates) =>
        _processes.Publish(new GameProcessSnapshot(GameProcessStatus.SelectionRequired, null, candidates, "Choose one."));

    private void Running(GameProcessInfo selected, params GameProcessInfo[] candidates) =>
        _processes.Publish(new GameProcessSnapshot(GameProcessStatus.Running, selected, candidates, null));

    private void Hunt(HuntingState state) => _hunting.Publish(HuntingSnapshot.Initial with { Sequence = 1, State = state });

    [Fact]
    public void Hidden_WithNoGameOrASingleGame()
    {
        using var vm = Create();
        Assert.False(vm.IsVisible);

        Running(Instance(1), Instance(1));

        Assert.False(vm.IsVisible);
        Assert.Null(vm.Hint);
    }

    [Fact]
    public void SeveralGames_ShowTheSelector_WithEveryInstanceAndItsWindowTitle()
    {
        _windows.Candidates.Add(new WindowCandidate(2, "lineage", "Lineage Classic - Knight", "LinClass"));
        _windows.Candidates.Add(new WindowCandidate(99, "notepad", "Notes", "Notepad"));
        using var vm = Create();

        SelectionRequired(Instance(1), Instance(2), Instance(3, restricted: true));

        Assert.True(vm.IsVisible);
        Assert.Equal(ProcessSelectionViewModel.SelectionRequiredHint, vm.Hint);
        Assert.Equal([1, 2, 3], vm.Candidates.Select(c => c.ProcessId));
        Assert.Null(vm.Candidates[0].WindowTitle);
        Assert.Equal("Lineage Classic - Knight", vm.Candidates[1].WindowTitle);
        Assert.Contains("PID 2", vm.Candidates[1].DisplayText, StringComparison.Ordinal);
        Assert.Contains("\"Lineage Classic - Knight\"", vm.Candidates[1].DisplayText, StringComparison.Ordinal);
        Assert.Contains("started ", vm.Candidates[1].DisplayText, StringComparison.Ordinal);
        Assert.EndsWith("(restricted)", vm.Candidates[2].DisplayText, StringComparison.Ordinal);
        Assert.Same(vm.Candidates[0], vm.SelectedCandidate); // Oldest first, pre-selected.
    }

    [Fact]
    public void Select_SelectsTheChosenInstance_ThroughTheProcessMonitor()
    {
        using var vm = Create();
        SelectionRequired(Instance(1), Instance(2));
        vm.SelectedCandidate = vm.Candidates[1];

        vm.SelectCommand.Execute(null);

        Assert.Equal([2], _processes.Selected);
        Assert.Equal(2, _processes.Current.Process?.ProcessId);
        Assert.Equal("Selected lineage (PID 2).", vm.Message);
        Assert.Null(vm.Hint); // No longer required.
        Assert.False(vm.SelectCommand.CanExecute(null)); // Already the selected instance.
        Assert.True(vm.ClearCommand.CanExecute(null));
    }

    [Fact]
    public void SelectingAnInstanceThatJustExited_IsExplained()
    {
        using var vm = Create();
        SelectionRequired(Instance(1), Instance(2));
        vm.SelectedCandidate = new ProcessCandidateItem(Instance(7), null); // Gone meanwhile.

        vm.SelectCommand.Execute(null);

        Assert.Equal([7], _processes.Selected);
        Assert.Equal("PID 7 is no longer running; choose another instance.", vm.Message);
    }

    [Fact]
    public void Clear_ClearsTheSelection_AndAChoiceIsRequiredAgain()
    {
        using var vm = Create();
        Running(Instance(1), Instance(1), Instance(2));
        Assert.True(vm.IsVisible);

        vm.ClearCommand.Execute(null);

        Assert.Equal(1, _processes.ClearCount);
        Assert.Equal(GameProcessStatus.SelectionRequired, _processes.Current.Status);
        Assert.Equal(ProcessSelectionViewModel.SelectionRequiredHint, vm.Hint);
        Assert.False(vm.ClearCommand.CanExecute(null)); // Nothing selected now.
    }

    [Theory]
    [InlineData(HuntingState.Searching, false)]
    [InlineData(HuntingState.Targeting, false)]
    [InlineData(HuntingState.Attacking, false)]
    [InlineData(HuntingState.Recovery, false)]
    [InlineData(HuntingState.Paused, false)]
    [InlineData(HuntingState.Idle, true)]
    [InlineData(HuntingState.Stopped, true)]
    [InlineData(HuntingState.Error, true)]
    public void TheInstanceCanOnlyBeChanged_WhenNoHuntIsRunningOrPaused(HuntingState state, bool allowed)
    {
        using var vm = Create();
        Running(Instance(1), Instance(1), Instance(2));
        vm.SelectedCandidate = vm.Candidates[1];

        Hunt(state);

        Assert.Equal(allowed, vm.SelectCommand.CanExecute(null));
        Assert.Equal(allowed, vm.ClearCommand.CanExecute(null));
        Assert.Equal(allowed ? null : ProcessSelectionViewModel.LockedWhileHuntingHint, vm.Hint);

        vm.SelectCommand.Execute(null); // Even if invoked directly, nothing changes while locked.
        Assert.Equal(allowed ? new[] { 2 } : Array.Empty<int>(), _processes.Selected);
    }

    [Fact]
    public void ALateOlderHuntingEvent_DoesNotLockTheSelectionAgain()
    {
        using var vm = Create();
        Running(Instance(1), Instance(1), Instance(2));
        vm.SelectedCandidate = vm.Candidates[1];
        _hunting.Publish(HuntingSnapshot.Initial with { Sequence = 5, State = HuntingState.Stopped });

        _hunting.Deliver(HuntingSnapshot.Initial with { Sequence = 4, State = HuntingState.Searching });

        Assert.True(vm.SelectCommand.CanExecute(null));
        Assert.Null(vm.Hint);
    }

    [Fact]
    public void CandidateChanges_KeepTheUsersChoice_AndDropVanishedInstances()
    {
        using var vm = Create();
        SelectionRequired(Instance(1), Instance(2));
        vm.SelectedCandidate = vm.Candidates[1];

        SelectionRequired(Instance(1), Instance(2), Instance(3));
        Assert.Equal(2, vm.SelectedCandidate?.ProcessId);

        SelectionRequired(Instance(1), Instance(3));
        Assert.Equal(1, vm.SelectedCandidate?.ProcessId);
        Assert.Equal([1, 3], vm.Candidates.Select(c => c.ProcessId));
    }

    [Fact]
    public void WindowTitles_AreReadOnlyWhenTheCandidatesChange_OrOnRefresh()
    {
        using var vm = Create();
        SelectionRequired(Instance(1), Instance(2));
        var calls = _windows.Calls;

        SelectionRequired(Instance(1), Instance(2)); // Same set (e.g. a detail changed): no re-enumeration.
        Assert.Equal(calls, _windows.Calls);

        _windows.Candidates.Add(new WindowCandidate(1, "lineage", "Lineage Classic - Mage", "LinClass"));
        vm.RefreshCommand.Execute(null);
        Assert.Equal(calls + 1, _windows.Calls);
        Assert.Equal("Lineage Classic - Mage", vm.Candidates[0].WindowTitle);
    }

    [Fact]
    public void FailingWindowEnumeration_StillListsTheInstances()
    {
        _windows.Throw = new InvalidOperationException("enumeration failed");
        using var vm = Create();

        SelectionRequired(Instance(1), Instance(2));

        Assert.Equal(2, vm.Candidates.Count);
        Assert.All(vm.Candidates, c => Assert.Null(c.WindowTitle));
    }

    [Fact]
    public void Dispose_Unsubscribes()
    {
        var vm = Create();
        Assert.True(_processes.HasSubscribers && _hunting.HasSubscribers);

        vm.Dispose();

        Assert.False(_processes.HasSubscribers);
        Assert.False(_hunting.HasSubscribers);
    }
}
