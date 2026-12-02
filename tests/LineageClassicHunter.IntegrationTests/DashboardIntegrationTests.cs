using LineageClassicHunter.App.ViewModels;
using LineageClassicHunter.IntegrationTests.Harness;
using Microsoft.Extensions.DependencyInjection;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>The dashboard displays the real services' states and drives them (spec 13.6: "UI must display actual application service states").</summary>
public sealed class DashboardIntegrationTests
{
    [Fact]
    public async Task Dashboard_ShowsTheRealHunt_AndItsButtonsControlIt()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 4, 0);
        host.World.AddMonster(2, "Goblin", -4, 0);
        var dashboard = host.Services.GetRequiredService<DashboardViewModel>();
        string Read(Func<DashboardViewModel, string> property) => host.Dispatcher.Read(() => property(dashboard));

        await host.StartAsync();
        await HunterHost.WaitUntil(() => Read(d => d.ApplicationStatusText) == "Running", "the dashboard shows Running");
        await HunterHost.WaitUntil(() => Read(d => d.GameStateText).StartsWith("Ready", StringComparison.Ordinal), "the dashboard shows the game state");
        Assert.Equal(StatusTone.Good, host.Dispatcher.Read(() => dashboard.GameStateTone));
        Assert.True(dashboard.StartCommand.CanExecute(null));

        dashboard.StartCommand.Execute(null);

        await HunterHost.WaitUntil(() => Read(d => d.KillCountText) == "2", "the dashboard counts both kills");
        Assert.Equal(StatusTone.Good, host.Dispatcher.Read(() => dashboard.HuntingTone));
        Assert.NotEqual(DashboardViewModel.NotAvailableText, Read(d => d.RuntimeDurationText));
        Assert.StartsWith("Executing", Read(d => d.AutomationText), StringComparison.Ordinal);
        Assert.True(host.Dispatcher.Read(() => dashboard.PauseCommand.CanExecute(null) && dashboard.StopCommand.CanExecute(null)));
        Assert.Contains(host.Dispatcher.Read(() => dashboard.RecentActivity.ToList()), e => e.Message.Contains("Killed", StringComparison.Ordinal));

        dashboard.PauseCommand.Execute(null);
        await HunterHost.WaitUntil(() => Read(d => d.HuntingStatusText).StartsWith("Paused", StringComparison.Ordinal), "the dashboard shows Paused");
        Assert.Equal(StatusTone.Warning, host.Dispatcher.Read(() => dashboard.HuntingTone));

        await dashboard.StopCommand.ExecuteAsync();
        await HunterHost.WaitUntil(() => host.Dispatcher.Read(() => dashboard.StartCommand.CanExecute(null)), "Start is available again");
        Assert.Equal(StatusTone.Inactive, host.Dispatcher.Read(() => dashboard.HuntingTone));
    }
}
