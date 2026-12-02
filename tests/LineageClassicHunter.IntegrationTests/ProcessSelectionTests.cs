using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.ViewModels;
using LineageClassicHunter.IntegrationTests.Harness;
using LineageClassicHunter.WindowsIntegration.Native;
using Microsoft.Extensions.DependencyInjection;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>
/// Runtime game-instance selection through the real container (correction C3): with several game processes running, the
/// dashboard's selector drives the real <see cref="IProcessMonitor"/>, and the choice reaches the centralized game state.
/// </summary>
public sealed class ProcessSelectionTests
{
    private const int FirstPid = 900_001;
    private const int SecondPid = 900_002;

    private static readonly DateTimeOffset Started = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    private static HunterHost CreateHostWithTwoInstances(FakeNativeProcessApi processes)
    {
        processes.Add(FirstPid, Started);
        processes.Add(SecondPid, Started.AddMinutes(5));
        return HunterHost.Create(
            new Dictionary<string, string?>
            {
                ["WindowsIntegration:GameProcessNames:0"] = FakeNativeProcessApi.GameProcessName,
                ["WindowsIntegration:PollingIntervalMilliseconds"] = "100",
                ["GameState:PollingIntervalMilliseconds"] = "50",
                ["Hunting:TickIntervalMilliseconds"] = "50",
                ["Detection:Enabled"] = "false",
            },
            useGame: false, // Only the process list is simulated; window, memory and game state are the real modules.
            configure: services => services.AddSingleton<INativeProcessApi>(processes));
    }

    /// <summary>
    /// Waits until the monitor requires a selection <b>and</b> the selector shows both instances: the monitor raises its
    /// change event just after updating <see cref="IProcessMonitor.Current"/>, so the view model can be a moment behind.
    /// </summary>
    private static Task WaitForBothInstances(HunterHost host, IProcessMonitor monitor, ProcessSelectionViewModel selector) =>
        HunterHost.WaitUntil(
            () => monitor.Current.Status == GameProcessStatus.SelectionRequired && host.Dispatcher.Read(() => selector.Candidates.Count) == 2,
            "a selection is required and the selector lists both instances");

    [Fact]
    public async Task SeveralInstances_RequireASelection_AndTheDashboardChoiceReachesTheGameState()
    {
        var processes = new FakeNativeProcessApi();
        await using var host = CreateHostWithTwoInstances(processes);
        var monitor = host.Services.GetRequiredService<IProcessMonitor>();
        var selector = host.Services.GetRequiredService<DashboardViewModel>().ProcessSelection;
        await host.StartAsync();

        await WaitForBothInstances(host, monitor, selector);
        Assert.Equal(GameStateStatus.Unavailable, host.GameState.Current.Status); // No instance chosen: no game data.
        Assert.True(host.Dispatcher.Read(() => selector.IsVisible));
        Assert.Equal(ProcessSelectionViewModel.SelectionRequiredHint, host.Dispatcher.Read(() => selector.Hint));
        Assert.Equal([FirstPid, SecondPid], host.Dispatcher.Read(() => selector.Candidates.Select(c => c.ProcessId).ToList()));

        host.Dispatcher.Read(() =>
        {
            selector.SelectedCandidate = selector.Candidates.Single(c => c.ProcessId == SecondPid);
            selector.SelectCommand.Execute(null);
            return true;
        });

        Assert.Equal(GameProcessStatus.Running, monitor.Current.Status);
        Assert.Equal(SecondPid, monitor.Current.Process!.ProcessId);
        await HunterHost.WaitUntil(() => host.GameState.Current.Client.ProcessId == SecondPid, "the game state follows the chosen instance");

        // The choice survives the monitor's polling; clearing it requires a choice again.
        await HunterHost.Idle(300);
        Assert.Equal(SecondPid, monitor.Current.Process?.ProcessId);
        host.Dispatcher.Read(() => { selector.ClearCommand.Execute(null); return true; });
        await HunterHost.WaitUntil(() => monitor.Current.Status == GameProcessStatus.SelectionRequired, "the selection is cleared");
    }

    [Fact]
    public async Task TheInstanceCannotBeChangedWhileAHuntIsRunning()
    {
        var processes = new FakeNativeProcessApi();
        await using var host = CreateHostWithTwoInstances(processes);
        var monitor = host.Services.GetRequiredService<IProcessMonitor>();
        var selector = host.Services.GetRequiredService<DashboardViewModel>().ProcessSelection;
        await host.StartAsync();
        await WaitForBothInstances(host, monitor, selector);
        host.Dispatcher.Read(() =>
        {
            selector.SelectedCandidate = selector.Candidates[0];
            selector.SelectCommand.Execute(null);
            selector.SelectedCandidate = selector.Candidates[1];
            return true;
        });
        Assert.True(host.Dispatcher.Read(() => selector.SelectCommand.CanExecute(null)));

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Hunting.Current.IsActive || host.Hunting.Current.State == HuntingState.Error, "the hunt runs");

        Assert.False(host.Dispatcher.Read(() => selector.SelectCommand.CanExecute(null)));
        Assert.False(host.Dispatcher.Read(() => selector.ClearCommand.CanExecute(null)));
        Assert.Equal(ProcessSelectionViewModel.LockedWhileHuntingHint, host.Dispatcher.Read(() => selector.Hint));

        await host.Session.StopAsync(TestContext.Current.CancellationToken);
        await HunterHost.WaitUntil(() => host.Dispatcher.Read(() => selector.SelectCommand.CanExecute(null)), "selection is possible again after Stop");
        Assert.Equal(FirstPid, monitor.Current.Process?.ProcessId);
    }

    [Fact]
    public async Task ChosenInstanceExiting_IsReported_AndTheOtherBecomesTheOnlyCandidate()
    {
        var processes = new FakeNativeProcessApi();
        await using var host = CreateHostWithTwoInstances(processes);
        var monitor = host.Services.GetRequiredService<IProcessMonitor>();
        var selector = host.Services.GetRequiredService<DashboardViewModel>().ProcessSelection;
        await host.StartAsync();
        await WaitForBothInstances(host, monitor, selector);
        host.Dispatcher.Read(() =>
        {
            selector.SelectedCandidate = selector.Candidates.Single(c => c.ProcessId == SecondPid);
            selector.SelectCommand.Execute(null);
            return true;
        });

        processes.Remove(SecondPid);

        // One instance left: it is selected automatically and the selector disappears.
        await HunterHost.WaitUntil(() => monitor.Current.Process?.ProcessId == FirstPid, "the remaining instance is selected");
        await HunterHost.WaitUntil(() => !host.Dispatcher.Read(() => selector.IsVisible), "the selector hides");
    }
}
