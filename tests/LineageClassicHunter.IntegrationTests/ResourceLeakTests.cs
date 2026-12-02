using System.Diagnostics;
using LineageClassicHunter.IntegrationTests.Harness;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>Tests that measure the whole process (threads, handles) must not share it with other running tests.</summary>
[CollectionDefinition(nameof(ProcessMeasurements), DisableParallelization = true)]
public sealed class ProcessMeasurements;

/// <summary>
/// Resource management (spec Phase 10): repeated sessions release their threads and handles. Runs with parallelization
/// disabled: other tests' thread-pool activity in the same process would otherwise skew the measurement.
/// </summary>
[Collection(nameof(ProcessMeasurements))]
public sealed class ResourceLeakTests
{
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
