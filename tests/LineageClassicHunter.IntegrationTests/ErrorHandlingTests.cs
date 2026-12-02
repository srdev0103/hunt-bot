using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.IntegrationTests.Harness;
using Microsoft.Extensions.DependencyInjection;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>Failures in one place are contained, reported and recovered from (spec 5, 7.3, 13.4).</summary>
public sealed class ErrorHandlingTests
{
    [Fact]
    public async Task GameOutage_PutsTheHuntInError_StopsInput_AndRecoversAutomatically()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 6, 0);
        host.World.DamagePerHit = 0.02;
        await host.StartAsync();
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Input.EventCount > 0, "input starts");

        host.World.Available = false; // The game stops answering.

        await HunterHost.WaitUntil(() => host.Hunting.Current.State == HuntingState.Error, "the hunt reports an error");
        Assert.Equal(HuntingErrorKind.GameUnavailable, host.Hunting.Current.ErrorKind);
        await HunterHost.Idle(150);
        var during = host.Input.EventCount;
        await HunterHost.Idle(400);
        Assert.Equal(during, host.Input.EventCount); // No input while in Error.

        host.World.Available = true;

        await HunterHost.WaitUntil(() => host.Hunting.Current.IsActive, "the hunt recovers by itself");
        await HunterHost.WaitUntil(() => host.Input.EventCount > during, "input resumes after recovery");
        Assert.Contains(host.Services.GetRequiredService<IActivityFeed>().GetRecent(), e => e.Level >= ActivityLevel.Warning);
    }

    [Fact]
    public async Task PlayerDeath_EndsInError_WithoutAnyFurtherInput()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 6, 0);
        host.World.DamagePerHit = 0.02;
        await host.StartAsync();
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Input.EventCount > 0, "input starts");

        host.World.SetPlayerHp(0);

        await HunterHost.WaitUntil(() => host.Hunting.Current is { State: HuntingState.Error, ErrorKind: HuntingErrorKind.PlayerDead }, "the hunt reports the death");
        await HunterHost.Idle(150);
        var after = host.Input.EventCount;
        await HunterHost.Idle(500);
        Assert.Equal(after, host.Input.EventCount);
        Assert.DoesNotContain(host.World.HealScanCode, host.Input.Keys); // A dead player is never "healed".
    }

    [Fact]
    public async Task BlockedInput_FaultsAutomationOnly_AndRecoversWhenWindowsAcceptsInputAgain()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 3, 0);
        await host.StartAsync();
        host.Input.Blocked = true; // E.g. the game runs as administrator.
        Assert.True(host.Session.Start().Accepted);

        await HunterHost.WaitUntil(() => host.Automation.Current.Status == AutomationStatus.Faulted, "automation reports blocked input");
        Assert.Contains("administrator", host.Automation.Current.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.True(host.Hunting.Current.IsActive); // The rest of the application keeps running.
        Assert.Equal(ApplicationState.Running, host.Application.State);

        host.Input.Blocked = false;

        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "the hunt succeeds once input is accepted");
    }

    [Fact]
    public async Task AFailingDataProvider_IsIsolated_AndReported()
    {
        await using var host = HunterHost.Create(configure: services => services.AddSingleton<IGameStateDataProvider, ThrowingProvider>());
        host.World.AddMonster(1, "Orc", 3, 0);
        await host.StartAsync();

        await HunterHost.WaitUntil(() => host.GameState.Current.Status == GameStateStatus.Ready, "the game state is built from the healthy provider");
        var broken = Assert.Single(host.GameState.Current.Providers, p => p.Name == ThrowingProvider.ProviderName);
        Assert.False(broken.IsAvailable);

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "the hunt still works");
    }

    [Fact]
    public async Task AThrowingSubscriber_DoesNotBreakTheHuntOrOtherSubscribers()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 3, 0);
        var delivered = 0;
        host.Hunting.Changed += (_, _) => throw new InvalidOperationException("A buggy observer.");
        host.Hunting.Changed += (_, _) => Interlocked.Increment(ref delivered);
        host.GameState.Changed += (_, _) => throw new InvalidOperationException("Another buggy observer.");
        await host.StartAsync();

        Assert.True(host.Session.Start().Accepted);

        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "the hunt completes despite the faulty observers");
        Assert.True(Volatile.Read(ref delivered) > 0);
    }

    [Fact]
    public async Task AModuleFailingAtStartup_RollsBackTheModulesAlreadyStarted()
    {
        await using var host = HunterHost.Create(configure: services => services.AddSingleton<IApplicationModule, FailingModule>());

        await Assert.ThrowsAnyAsync<Exception>(host.StartAsync);

        Assert.Equal(ApplicationState.Faulted, host.Application.State);
        // Game State (order 400) started before the failing module (450) and must have been shut down again:
        // its polling stops, so the state no longer changes.
        var sequence = host.GameState.Current.Sequence;
        await HunterHost.Idle(300);
        Assert.Equal(sequence, host.GameState.Current.Sequence);
        Assert.Equal(0, host.Input.EventCount);
    }

    private sealed class ThrowingProvider : IGameStateDataProvider
    {
        public const string ProviderName = "Broken provider";

        public string Name => ProviderName;

        public GameDataSourceKind Kind => GameDataSourceKind.ScreenAnalysis;

        public int Priority => 500;

        public GameStateContribution Collect() => throw new InvalidOperationException("Simulated provider failure.");
    }

    private sealed class FailingModule : IApplicationModule
    {
        public string Name => "Failing test module";

        public int Order => 450;

        public Task InitializeAsync(CancellationToken cancellationToken) =>
            Task.FromException(new InvalidOperationException("Simulated module start failure."));

        public Task ShutdownAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
