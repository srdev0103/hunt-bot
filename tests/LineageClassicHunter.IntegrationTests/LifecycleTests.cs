using System.Diagnostics;
using System.IO;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.IntegrationTests.Harness;
using Microsoft.Extensions.DependencyInjection;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>Complete application lifecycle and resource management (spec Phase 10, 13.6).</summary>
public sealed class LifecycleTests
{
    [Fact]
    public async Task ShippedApplication_StartsAndStopsCleanly_AndLogsIt()
    {
        var host = HunterHost.Create(useGame: false); // Exactly as shipped: no game configured.
        host.DeleteFolderOnDispose = false; // The log is read after disposal (which flushes it).
        var logDirectory = host.LogDirectory;
        await using (host)
        {
            await host.StartAsync();
            Assert.Equal(ApplicationState.Running, host.Application.State);

            var modules = host.Services.GetServices<IApplicationModule>().OrderBy(m => m.Order).Select(m => m.Name).ToList();
            Assert.Equal(["Logging & Monitoring", "Windows Integration", "Memory Inspection", "Screen Analysis", "Game State", "Detection", "Monster Tracking", "Decision Engine", "Hunting Engine", "Automation"], modules);
            await HunterHost.WaitUntil(
                () => host.Services.GetRequiredService<IProcessMonitor>().Current.Status == GameProcessStatus.NotConfigured,
                "Windows Integration reports that no game is configured");

            await host.Application.StopAsync(TestContext.Current.CancellationToken);
            Assert.Equal(ApplicationState.Stopped, host.Application.State);

            var feed = host.Services.GetRequiredService<IActivityFeed>().GetRecent().Select(e => e.Message).ToList();
            Assert.Contains("Application started", feed);
            Assert.Contains("Application stopped", feed);
        }

        // Disposing the container flushed the log file.
        try
        {
            var log = string.Concat(Directory.GetFiles(logDirectory, "*.log").Select(File.ReadAllText));
            Assert.Contains("Application started", log, StringComparison.Ordinal);
            Assert.Contains("Application stopped", log, StringComparison.Ordinal);
        }
        finally
        {
            HunterHost.DeleteFolder(Path.GetDirectoryName(logDirectory)!);
        }
    }

    [Fact]
    public async Task ShutdownDuringAHunt_StopsTheHuntAndAllInput_Promptly()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 6, 0);
        host.World.DamagePerHit = 0.01;
        await host.StartAsync();
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Hunting.Current.State == HuntingState.Attacking, "the hunt is attacking");

        var clock = Stopwatch.StartNew();
        await host.Application.StopAsync(TestContext.Current.CancellationToken);
        clock.Stop();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"Shutdown took {clock.Elapsed}.");
        Assert.Equal(ApplicationState.Stopped, host.Application.State);
        Assert.Equal(HuntingState.Stopped, host.Hunting.Current.State);
        Assert.NotEqual(AutomationStatus.Executing, host.Automation.Current.Status);
        var after = host.Input.EventCount;
        await HunterHost.Idle(400);
        Assert.Equal(after, host.Input.EventCount);
    }

    [Fact]
    public async Task HuntingControls_FollowTheStateMachine_ThroughARealSession()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 6, 0);
        host.World.DamagePerHit = 0.02;
        await host.StartAsync();

        Assert.False(host.Session.Pause().Accepted);   // Nothing to pause yet.
        Assert.False(host.Session.Resume().Accepted);
        Assert.True(host.Session.Start().Accepted);
        Assert.False(host.Session.Start().Accepted);   // No duplicate start (spec 7.3).
        Assert.True(host.Session.Pause().Accepted);
        Assert.False(host.Session.Pause().Accepted);
        Assert.True(host.Session.Resume().Accepted);
        Assert.True((await host.Session.StopAsync(TestContext.Current.CancellationToken)).Accepted);
        Assert.False((await host.Session.StopAsync(TestContext.Current.CancellationToken)).Accepted);
        Assert.True(host.Session.Start().Accepted);    // A stopped hunt can start again.
        await HunterHost.WaitUntil(() => host.Hunting.Current.IsActive, "the new session runs");
    }

    [Fact]
    public async Task RepeatedSessions_DoNotLeakThreadsOrHandles()
    {
        // Warm up: JIT, thread-pool growth, logging infrastructure.
        await RunOneSessionAsync();

        var (threadsBefore, handlesBefore) = Measure();
        for (var i = 0; i < 5; i++)
        {
            await RunOneSessionAsync();
        }

        var (threadsAfter, handlesAfter) = Measure();

        // A leak of one worker or handle per session would grow by at least 5; allow pool fluctuation.
        Assert.True(threadsAfter - threadsBefore < 8, $"Threads grew from {threadsBefore} to {threadsAfter}.");
        Assert.True(handlesAfter - handlesBefore < 100, $"Handles grew from {handlesBefore} to {handlesAfter}.");
    }

    private static async Task RunOneSessionAsync()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 2, 0);
        await host.StartAsync();
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "the session's monster is dead");
        await host.Application.StopAsync(TestContext.Current.CancellationToken);
    }

    private static (int Threads, int Handles) Measure()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Thread.Sleep(300); // Let finished timers and pool threads settle.
        using var process = Process.GetCurrentProcess();
        return (process.Threads.Count, process.HandleCount);
    }
}
