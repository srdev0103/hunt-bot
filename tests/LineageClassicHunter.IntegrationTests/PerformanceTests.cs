using System.Diagnostics;
using System.Globalization;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.IntegrationTests.Harness;
using Microsoft.Extensions.DependencyInjection;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>
/// Application performance (spec Phase 10: "Validate application performance"). Budgets are about ten times the
/// measured cost on a normal desktop, so the tests catch regressions (an accidental O(n²) or blocking call) without
/// being flaky. Measured values are written to the test output.
/// </summary>
public sealed class PerformanceTests
{
    private const int Monsters = 200;   // Far more than a real screen holds.
    private const int Iterations = 200;

    [Fact]
    public async Task DecisionPipeline_With200Monsters_StaysWellInsideOneHuntingTick()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonsters(Monsters, radius: 12);
        var tracker = host.Services.GetRequiredService<IMonsterTracker>();
        var advisor = host.Services.GetRequiredService<IDecisionAdvisor>();

        // Modules are not started: each stage is called directly so it can be timed on its own.
        for (var i = 0; i < 20; i++)
        {
            host.GameState.Refresh();
            tracker.Update();
            advisor.Evaluate();
        }

        var gameState = new List<double>();
        var tracking = new List<double>();
        var decision = new List<double>();
        for (var i = 0; i < Iterations; i++)
        {
            gameState.Add(Time(() => host.GameState.Refresh()));
            tracking.Add(Time(() => tracker.Update()));
            decision.Add(Time(() => advisor.Evaluate()));
        }

        Assert.Equal(Monsters, tracker.Current.Monsters.Count);
        Assert.NotNull(advisor.Current.Result?.Target);
        Report("Game state refresh", gameState);
        Report("Tracking update", tracking);
        Report("Decision", decision);

        // The hunting tick is 200 ms by default; the whole chain must use only a small part of it.
        AssertBudget("Game state refresh", gameState, averageMs: 10, p95Ms: 25);
        AssertBudget("Tracking update", tracking, averageMs: 10, p95Ms: 25);
        AssertBudget("Decision", decision, averageMs: 10, p95Ms: 25);
        var chain = gameState.Select((g, i) => g + tracking[i] + decision[i]).ToList();
        Report("Whole chain", chain);
        AssertBudget("Whole chain", chain, averageMs: 20, p95Ms: 50);
    }

    [Fact]
    public async Task Responsiveness_InputStartsQuickly_AndAKillCycleCompletesInAboutASecond()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 2, 0);
        await host.StartAsync();
        await HunterHost.WaitUntil(() => host.GameState.Current.Monsters.Count == 1, "the monster is known");

        var clock = Stopwatch.StartNew();
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Input.EventCount > 0, "the first input");
        var firstInput = clock.Elapsed;
        await HunterHost.WaitUntil(() => host.Hunting.Current.Statistics.ConfirmedKills == 1, "the kill");
        var kill = clock.Elapsed;

        Write($"Start → first input: {firstInput.TotalMilliseconds:N0} ms; start → kill (3 hits): {kill.TotalMilliseconds:N0} ms");
        Assert.True(firstInput < TimeSpan.FromSeconds(1), $"First input after {firstInput}.");
        Assert.True(kill < TimeSpan.FromSeconds(5), $"Kill after {kill}.");
    }

    [Fact]
    public async Task RunningHunt_KeepsMemoryStable()
    {
        await using var host = HunterHost.Create();
        host.World.AddMonster(1, "Orc", 6, 0);
        host.World.DamagePerHit = 0; // An endless fight: every module stays busy.
        await host.StartAsync();
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.World.Hits > 5, "the fight is under way");

        var before = ManagedMemory();
        await HunterHost.Idle(3_000);
        var after = ManagedMemory();

        Write($"Managed heap during a 3 s fight: {before / 1024:N0} KB → {after / 1024:N0} KB; hits {host.World.Hits}");
        Assert.True(after - before < 20 * 1024 * 1024, $"Managed memory grew by {(after - before) / 1024 / 1024} MB in 3 s.");
    }

    private static double Time(Action action)
    {
        var start = Stopwatch.GetTimestamp();
        action();
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private static long ManagedMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private static double Percentile(List<double> values, double percentile)
    {
        var sorted = values.Order().ToList();
        return sorted[(int)Math.Ceiling(percentile * sorted.Count) - 1];
    }

    private static void AssertBudget(string name, List<double> values, double averageMs, double p95Ms)
    {
        Assert.True(values.Average() < averageMs, $"{name}: average {values.Average():N2} ms exceeds {averageMs} ms.");
        Assert.True(Percentile(values, 0.95) < p95Ms, $"{name}: p95 {Percentile(values, 0.95):N2} ms exceeds {p95Ms} ms.");
    }

    private static void Report(string name, List<double> values) =>
        Write(string.Create(CultureInfo.InvariantCulture, $"{name} ({Monsters} monsters): avg {values.Average():N3} ms, p95 {Percentile(values, 0.95):N3} ms, max {values.Max():N3} ms"));

    private static void Write(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);
}
