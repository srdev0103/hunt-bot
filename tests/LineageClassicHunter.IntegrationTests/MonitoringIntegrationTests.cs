using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.IntegrationTests.Harness;
using Microsoft.Extensions.DependencyInjection;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>
/// Module 10 (Logging &amp; Monitoring) observing the real application (correction C5): activity records, hunting
/// statistics and the error log, built from the other modules' events only.
/// </summary>
public sealed class MonitoringIntegrationTests
{
    private static IActivityLogger Activity(HunterHost host) => host.Services.GetRequiredService<IActivityLogger>();

    private static IHuntingStatisticsMonitor Statistics(HunterHost host) => host.Services.GetRequiredService<IHuntingStatisticsMonitor>();

    private static List<ActivityKind> Kinds(HunterHost host) => [.. Activity(host).GetRecent().Select(r => r.Kind)];

    [Fact]
    public async Task AHunt_IsRecordedAsActivity_AndItsStatisticsMatchTheHuntingEngine()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 3, 0);
        host.World.AddMonster(2, "Goblin", -3, 0);
        await host.StartAsync();

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Hunting.Current.Statistics.ConfirmedKills == 2, "both kills are confirmed");
        host.World.SetPlayerHp(300);
        await HunterHost.WaitUntil(() => Kinds(host).Contains(ActivityKind.HealingUsed), "the heal is recorded");
        await host.Session.StopAsync(TestContext.Current.CancellationToken);

        var kinds = Kinds(host);
        Assert.Equal(ActivityKind.SessionStarted, kinds.First(k => k is ActivityKind.SessionStarted or ActivityKind.TargetAcquired));
        Assert.Equal(2, kinds.Count(k => k == ActivityKind.TargetAcquired));
        Assert.Equal(2, kinds.Count(k => k == ActivityKind.ConfirmedKill));
        Assert.Equal(ActivityKind.SessionStopped, kinds[^1]);
        var kills = Activity(host).GetRecent().Where(r => r.Kind == ActivityKind.ConfirmedKill).Select(r => r.TargetName).Order();
        Assert.Equal(["Goblin", "Orc"], kills);

        // The statistics are the engine's counts plus what Module 10 derives from the activity.
        var session = Assert.Single(Statistics(host).History);
        Assert.Equal((2, 0, 0, 2), (session.ConfirmedKills, session.ProbableKills, session.TargetsLost, session.TargetsAcquired));
        Assert.NotNull(session.AverageTimeToKill);
        Assert.True(session.HealingUses >= 1);
        Assert.True(session.ActiveTime > TimeSpan.Zero);
        Assert.NotNull(session.EndedAt);
    }

    [Fact]
    public async Task ActivityRecords_AppearInTheDashboardsActivityFeed_OnceEach()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 3, 0);
        await host.StartAsync();

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Hunting.Current.Statistics.ConfirmedKills == 1, "the kill is confirmed");
        await HunterHost.WaitUntil(
            () => host.Services.GetRequiredService<IActivityFeed>().GetRecent().Any(e => e.Source == "Activity" && e.Message.StartsWith("Killed Orc", StringComparison.Ordinal)),
            "the kill appears in the activity feed");

        // The Hunting Engine's own transition lines are Debug now (decision N): the kill is shown once, by Module 10.
        var feed = host.Services.GetRequiredService<IActivityFeed>().GetRecent();
        Assert.Single(feed, e => e.Message.Contains("Killed Orc", StringComparison.Ordinal));
        Assert.DoesNotContain(feed, e => e.Source == "HuntingEngine" && e.Message.StartsWith("Hunting ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GameOutage_IsRecordedAsDisconnectionErrorAndRecovery()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 3, 0);
        host.World.DamagePerHit = 0.02;
        await host.StartAsync();
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => Kinds(host).Contains(ActivityKind.TargetAcquired), "a target is engaged");

        host.World.Available = false;
        await HunterHost.WaitUntil(() => Kinds(host).Contains(ActivityKind.ErrorEntered), "the error is recorded");
        host.World.Available = true;
        await HunterHost.WaitUntil(() => Kinds(host).Contains(ActivityKind.ErrorRecovered), "the recovery is recorded");

        var kinds = Kinds(host);
        Assert.True(kinds.IndexOf(ActivityKind.GameDisconnected) < kinds.IndexOf(ActivityKind.ErrorEntered));
        Assert.Contains(ActivityKind.GameConnected, kinds);
        Assert.Contains(ActivityKind.TargetLost, kinds); // The engaged target was lost with the game data (C2).
        Assert.Equal(1, Statistics(host).Current.ErrorsByKind[Abstractions.Hunting.HuntingErrorKind.GameUnavailable]);
        Assert.True(Statistics(host).Current.AutomaticRecoveries >= 1);
    }

    [Fact]
    public async Task ErrorLog_CollectsWarningsAndErrorsFromEveryModule()
    {
        await using var host = HunterHost.Create(configure: services => services.AddSingleton<IGameStateDataProvider>(new ThrowingProvider()));
        var errors = host.Services.GetRequiredService<IErrorLog>();
        host.World.AddMonster(1, "Orc", 3, 0);
        await host.StartAsync();

        await HunterHost.WaitUntil(() => errors.Current.BySource.ContainsKey("GameStateManager"), "the provider failure is collected");
        host.World.Available = false;
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => errors.Current.BySource.ContainsKey("Activity"), "the hunt's warning activity is collected too");

        var snapshot = errors.Current;
        Assert.True(snapshot.Warnings >= 2);
        Assert.Contains(snapshot.Recent, e => e.Source == "GameStateManager" && e.ExceptionMessage == "Simulated provider failure.");

        errors.Clear();
        Assert.Equal(0, errors.Current.Total);
    }

    // ---------------- Part 2 (C6): performance, runtime status, diagnostics ----------------

    [Fact]
    public async Task PerformanceMonitoring_CollectsEveryModule_AndTheProcess()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 3, 0);
        await host.StartAsync();
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Hunting.Current.Statistics.ConfirmedKills == 1, "the kill is confirmed");

        var snapshot = host.Services.GetRequiredService<IPerformanceMonitor>().SampleNow();

        string[] modules = ["Windows Integration", "Memory Inspection", "Game State", "Detection", "Monster Tracking", "Decision Engine", "Hunting Engine", "Automation"];
        Assert.All(modules, module => Assert.Contains(snapshot.Metrics, m => m.Component == module && m.Name == "Runs"));
        foreach (var busy in new[] { "Game State", "Hunting Engine", "Automation", "Monster Tracking" })
        {
            Assert.True(snapshot.Metrics.Single(m => m.Component == busy && m.Name == "Runs").Value > 0, $"{busy} reported no runs.");
        }

        Assert.True(snapshot.Metrics.Single(m => m.Component == "Automation" && m.Name == "Inputs sent").Value > 0);
        Assert.NotNull(snapshot.Process);
        Assert.True(snapshot.Process!.WorkingSetMegabytes > 0);
    }

    [Fact]
    public async Task RuntimeStatus_FollowsTheModules_ThroughAnOutage()
    {
        await using var host = HunterHost.Create();
        var runtime = host.Services.GetRequiredService<IRuntimeStatusMonitor>();
        HealthLevel Health(string module) => runtime.Current.Modules.Single(m => m.Module == module).Health;
        host.World.AddMonster(1, "Orc", 3, 0);
        host.World.DamagePerHit = 0.02;
        await host.StartAsync();
        await HunterHost.WaitUntil(() => Health("Game State") == HealthLevel.Good, "the game state is healthy");
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => Health("Hunting Engine") == HealthLevel.Good, "the hunt is healthy");

        host.World.Available = false;
        await HunterHost.WaitUntil(() => Health("Hunting Engine") == HealthLevel.Error, "the hunt's error shows in the runtime status");
        Assert.Equal(HealthLevel.Error, runtime.Current.Overall);

        host.World.Available = true;
        await HunterHost.WaitUntil(() => Health("Hunting Engine") == HealthLevel.Good, "the recovery shows too");
    }

    [Fact]
    public async Task DiagnosticReport_DescribesTheRunningApplication_WithoutPrivatePaths()
    {
        await using var host = HunterHost.Create(exposure: WorldExposure.Memory);
        host.World.AddMonster(1, "Orc", 3, 0);
        await host.StartAsync();
        await HunterHost.WaitUntil(() => host.GameState.Current.Status == GameStateStatus.Ready, "the game state is Ready");
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Hunting.Current.Statistics.ConfirmedKills == 1, "the kill is confirmed");
        host.Services.GetRequiredService<IPerformanceMonitor>().SampleNow();

        var report = host.Services.GetRequiredService<IDiagnosticsProvider>().Create();
        var text = report.ToText();

        Assert.Contains("Module health", report.Sections.Select(s => s.Title));
        Assert.Contains("Attached", text, StringComparison.Ordinal);           // Memory inspection of "the game".
        Assert.Contains("8/8 fields valid", text, StringComparison.Ordinal);
        Assert.Contains("1 confirmed", text, StringComparison.Ordinal);        // Statistics.
        Assert.Contains("ConfirmedKill", text, StringComparison.Ordinal);      // Recent activity.
        Assert.Contains("8 field(s)", text, StringComparison.Ordinal);         // Configuration summary: counts only...
        Assert.DoesNotContain(host.Memory!.BaseAddress.ToString("X", System.Globalization.CultureInfo.InvariantCulture), text, StringComparison.OrdinalIgnoreCase); // ...never addresses.
        Assert.DoesNotContain(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), text, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ThrowingProvider : IGameStateDataProvider
    {
        public string Name => "Broken provider";

        public GameDataSourceKind Kind => GameDataSourceKind.ScreenAnalysis;

        public int Priority => 500;

        public GameStateContribution Collect() => throw new InvalidOperationException("Simulated provider failure.");
    }
}
