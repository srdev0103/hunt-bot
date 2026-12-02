using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Automation.Input;
using LineageClassicHunter.IntegrationTests.Harness;
using Microsoft.Extensions.DependencyInjection;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>
/// The real module boundaries end to end (correction C4). Unlike the other system tests, the game is not handed to the
/// Game State Provider directly: it is exposed as process memory (read by the real Windows Integration and Memory
/// Inspection) and/or as screen pixels (found by the real Detection Engine), so every module of spec 5.1 takes part:
/// Windows Integration → Memory Inspection → Game State → Detection → Tracking → Decision → Hunting → Automation.
/// </summary>
public sealed class BoundaryIntegrationTests
{
    private static IProcessMonitor Processes(HunterHost host) => host.Services.GetRequiredService<IProcessMonitor>();

    private static IMemoryInspector Memory(HunterHost host) => host.Services.GetRequiredService<IMemoryInspector>();

    private static IMonsterDetector Detector(HunterHost host) => host.Services.GetRequiredService<IMonsterDetector>();

    private static IMonsterTracker Tracker(HunterHost host) => host.Services.GetRequiredService<IMonsterTracker>();

    private static (int Confirmed, int Probable, int Lost) Counts(HunterHost host)
    {
        var statistics = host.Hunting.Current.Statistics;
        return (statistics.ConfirmedKills, statistics.ProbableKills, statistics.TargetsLost);
    }

    // ---------------- Windows Integration → Memory Inspection → Game State ----------------

    [Fact]
    public async Task MemoryPath_RealProcessIdentificationAndMemoryReads_DriveACompleteHunt()
    {
        await using var host = HunterHost.Create(exposure: WorldExposure.Memory);
        host.World.AddMonster(1, "Orc", 3, 0);
        host.World.AddMonster(2, "Goblin", -2, 2);
        await host.StartAsync();

        // Windows Integration identified "the game" (this process) by its configured name.
        await HunterHost.WaitUntil(() => Processes(host).Current.Status == GameProcessStatus.Running, "the game process is identified");
        Assert.Equal(Environment.ProcessId, Processes(host).Current.Process!.ProcessId);

        // Memory Inspection attached and read every field and the monster table through the configured pointer paths.
        await HunterHost.WaitUntil(() => Memory(host).Current is { Status: MemoryInspectionStatus.Attached, ValidFieldCount: 8 }, "all memory fields are valid");
        var monsters = Assert.Single(Memory(host).Current.Collections);
        Assert.Equal(2, monsters.Items.Count);

        // The Game State Provider built a Ready state from the memory provider (and the process provider's client data).
        await HunterHost.WaitUntil(() => host.GameState.Current.Status == GameStateStatus.Ready, "the game state is Ready");
        var state = host.GameState.Current;
        Assert.Contains(state.Providers, p => p is { Kind: GameDataSourceKind.Memory, IsAvailable: true });
        Assert.Equal(Environment.ProcessId, state.Client.ProcessId);
        Assert.Equal((ScriptedWorld.MaxHp, ScriptedWorld.MaxHp), (state.Player.Hp, state.Player.MaxHp));
        Assert.Equal(host.World.PlayerPosition.X, state.Player.Position!.Value.X, 6);
        Assert.Equal(["Goblin", "Orc"], state.Monsters.Select(m => m.Name).Order());

        // The rest of the chain hunts both monsters; memory shows them dead (HP 0), so the kills are confirmed.
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "both monsters are dead");
        await HunterHost.WaitUntil(() => host.Hunting.Current.Statistics.ConfirmedKills == 2, "both kills are confirmed");
        Assert.Equal((2, 0, 0), Counts(host));
        Assert.All(Tracker(host).Current.Monsters, m => Assert.True(m.Sources.HasFlag(TrackSources.GameState)));
    }

    [Fact]
    public async Task MemoryPath_PlayerHpReadFromMemory_TriggersHealing_AndTheHealIsReadBack()
    {
        await using var host = HunterHost.Create(exposure: WorldExposure.Memory);
        host.World.AddMonster(1, "Orc", 6, 0);
        await host.StartAsync();
        await HunterHost.WaitUntil(() => host.GameState.Current.Status == GameStateStatus.Ready, "the game state is Ready");
        Assert.True(host.Session.Start().Accepted);

        host.World.SetPlayerHp(300); // Written into the memory image; nothing tells the application directly.

        await HunterHost.WaitUntil(() => host.World.Heals > 0, "the heal key is pressed");
        await HunterHost.WaitUntil(() => host.GameState.Current.Player.Hp == ScriptedWorld.MaxHp, "the healed HP is read back from memory");
    }

    [Fact]
    public async Task MemoryPath_BrokenPointer_InvalidatesTheFields_StopsTheHunt_AndRecoversWhenRestored()
    {
        await using var host = HunterHost.Create(exposure: WorldExposure.Memory);
        host.World.AddMonster(1, "Orc", 3, 0);
        host.World.DamagePerHit = 0.02; // A long fight.
        await host.StartAsync();
        await HunterHost.WaitUntil(() => host.GameState.Current.Status == GameStateStatus.Ready, "the game state is Ready");
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.Hunting.Current.State == HuntingState.Attacking, "the hunt attacks");

        host.Memory!.BreakPlayerPointer(); // Like a game update moving the player structure.

        await HunterHost.WaitUntil(() => Memory(host).Current.ValidFieldCount == 0, "every player field becomes invalid");
        await HunterHost.WaitUntil(() => host.Hunting.Current.State == HuntingState.Error, "the hunt enters Error after the grace period");
        Assert.Equal(HuntingErrorKind.GameUnavailable, host.Hunting.Current.ErrorKind);
        Assert.NotEqual(GameStateStatus.Ready, host.GameState.Current.Status);
        Assert.Contains(host.GameState.Current.Issues, i => i.Subject.StartsWith("Player.", StringComparison.Ordinal));
        var inputsInError = host.Input.EventCount;

        host.Memory.RestorePlayerPointer();

        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "the hunt recovers and kills the monster");
        Assert.True(host.Input.EventCount > inputsInError);
    }

    [Fact]
    public async Task MemoryPath_AccessDenied_IsReportedAndNeverForced()
    {
        await using var host = HunterHost.Create(
            exposure: WorldExposure.Memory,
            configure: services => services.AddSingleton<IProcessMemoryProvider>(new DenyingMemoryProvider()));
        host.World.AddMonster(1, "Orc", 3, 0);
        await host.StartAsync();

        await HunterHost.WaitUntil(() => Memory(host).Current.Status == MemoryInspectionStatus.AccessDenied, "memory access is reported as denied");
        await HunterHost.WaitUntil(
            () => host.GameState.Current.Issues.Any(i => i.Subject == "Memory" && i.Message.Contains("AccessDenied", StringComparison.Ordinal)),
            "the game state reports the denial");
        Assert.NotEqual(GameStateStatus.Ready, host.GameState.Current.Status); // No player data without memory.

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.Idle(300);
        Assert.DoesNotContain(host.Input.Clicks, _ => true); // Nothing to act on: no input.
    }

    // ---------------- Detection → Tracking ----------------

    [Fact]
    public async Task DetectionPath_VisualOnlyMonsters_AreDetectedTrackedAndHunted()
    {
        // Player from memory, monsters only on screen: every target is a visual-only track (HP unknown).
        await using var host = HunterHost.Create(exposure: WorldExposure.MemoryPlayer | WorldExposure.Screen);
        host.World.AddMonster(1, "Orc", 3, 0);
        await host.StartAsync();

        await HunterHost.WaitUntil(() => Detector(host).Current is { Status: DetectionStatus.Ok, Detections.Count: 1 }, "the sprite is detected");
        var detection = Assert.Single(Detector(host).Current.Detections);
        Assert.Equal("Orc", detection.Label);
        Assert.True(detection.Confidence >= SyntheticScreen.TemplateThreshold);
        var expected = new WorldPosition(host.World.PlayerPosition.X + 3, host.World.PlayerPosition.Y, ScriptedWorld.MapId);
        Assert.True(detection.EstimatedPosition!.Value.DistanceTo(expected) < 0.1, $"Projected to {detection.EstimatedPosition}, expected {expected}.");

        await HunterHost.WaitUntil(() => Tracker(host).Current.Monsters.Count == 1, "the detection is tracked");
        var track = Assert.Single(Tracker(host).Current.Monsters);
        Assert.Equal(TrackSources.Visual, track.Sources);
        Assert.Null(track.HpRatio);

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "the visual-only monster is killed");

        // The corpse vanishes from the screen and there is no HP evidence: a probable kill, never a confirmed one.
        await HunterHost.WaitUntil(() => Counts(host) != (0, 0, 0), "the engagement ends");
        Assert.Equal((0, 1, 0), Counts(host));
    }

    [Fact]
    public async Task ScreenOnly_NoPositionFromAnySource_ThePlayerRelativeModeFindsApproachesAndKillsAMonster()
    {
        // Like a client whose memory cannot be read: the process and window are found, but nothing knows where the player
        // is. The player is assumed at the screen anchor; the monster is placed relative to it, approached and attacked.
        await using var host = HunterHost.Create(exposure: WorldExposure.Screen | WorldExposure.ScreenOnly);
        // Walk like a character (about 1.5 tiles per detection frame), not the default 3-tile jumps per click: every
        // step shifts the whole screen, and the tracker follows a monster only within Tracking:GateDistance per frame.
        host.World.MoveStep = 0.5;
        host.World.AddMonster(1, "Orc", 4, 0);
        await host.StartAsync();

        await HunterHost.WaitUntil(
            () => host.GameState.Current.ValueSources.Position == GameDataSourceKind.PlayerRelative,
            "the player is assumed at the screen anchor");
        Assert.Equal(PlayerRelative.Origin, host.GameState.Current.Player.Position);

        await HunterHost.WaitUntil(() => Detector(host).Current is { Status: DetectionStatus.Ok, Detections.Count: 1 }, "the sprite is detected");
        var detection = Assert.Single(Detector(host).Current.Detections);
        Assert.True(
            detection.EstimatedPosition!.Value.DistanceTo(new WorldPosition(4, 0)) < 0.1,
            $"Projected to {detection.EstimatedPosition}, expected 4 tiles east of the player.");

        var start = host.World.PlayerPosition;
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "the monster is approached and killed");

        Assert.NotEqual(start, host.World.PlayerPosition); // It had to walk: approach clicks worked in relative coordinates.
        await HunterHost.WaitUntil(() => Counts(host) != (0, 0, 0), "the engagement ends");
        Assert.Equal(0, Counts(host).Lost);
    }

    [Fact]
    public async Task ScreenOnly_IsOffByDefault_TheHuntStillWaitsForAPosition()
    {
        await using var host = HunterHost.Create(
            new Dictionary<string, string?> { ["GameState:PlayerRelativeWhenPositionUnknown"] = "false" },
            exposure: WorldExposure.Screen | WorldExposure.ScreenOnly);
        host.World.AddMonster(1, "Orc", 2, 0);
        await host.StartAsync();

        await HunterHost.WaitUntil(() => host.GameState.Current.Client.IsWindowAvailable, "the game window is found");
        Assert.Null(host.GameState.Current.Player.Position);
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.Idle(300);

        Assert.Equal(1, host.World.AliveMonsters);
        Assert.DoesNotContain(host.Input.Clicks, _ => true);
    }

    [Fact]
    public async Task FusedPath_DetectionsConfirmMemoryMonsters()
    {
        await using var host = HunterHost.Create(exposure: WorldExposure.Memory | WorldExposure.Screen, screenLabels: ["Orc", "Goblin"]);
        host.World.AddMonster(1, "Orc", 3, 0);
        host.World.AddMonster(2, "Goblin", -2, 2);
        await host.StartAsync();

        await HunterHost.WaitUntil(
            () => Tracker(host).Current.Monsters is { Count: 2 } tracks && tracks.All(t => t.Sources == (TrackSources.GameState | TrackSources.Visual)),
            "both memory monsters are confirmed by detections (one track each, no visual duplicates)");
        Assert.All(Tracker(host).Current.Monsters, t => Assert.NotNull(t.HpRatio)); // HP from memory.

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "both monsters are dead");
        await HunterHost.WaitUntil(() => host.Hunting.Current.Statistics.ConfirmedKills == 2, "both kills are confirmed by memory");
    }

    [Fact]
    public async Task DetectionPath_CaptureFailure_IsReported_AndTheHuntContinuesWhenCaptureWorksAgain()
    {
        await using var host = HunterHost.Create(exposure: WorldExposure.MemoryPlayer | WorldExposure.Screen);
        host.World.AddMonster(1, "Orc", 3, 0);
        host.Screen!.FailCaptures = true;
        await host.StartAsync();

        await HunterHost.WaitUntil(() => Detector(host).Current.Status == DetectionStatus.CaptureFailed, "the capture failure is reported");
        Assert.Empty(Tracker(host).Current.Monsters);
        Assert.True(host.Session.Start().Accepted);
        await HunterHost.Idle(200);
        Assert.Equal(1, host.World.AliveMonsters); // Nothing seen, nothing attacked.

        host.Screen.FailCaptures = false;

        await HunterHost.WaitUntil(() => host.World.AliveMonsters == 0, "the monster is found and killed once capture works");
    }

    [Fact]
    public async Task DetectionStopping_LetsVisualOnlyTracksAgeOut_ByTime()
    {
        await using var host = HunterHost.Create(
            new Dictionary<string, string?> { ["Tracking:MaxVisualTrackAgeSeconds"] = "0.5", ["Tracking:AgeingIntervalMilliseconds"] = "100" },
            exposure: WorldExposure.MemoryPlayer | WorldExposure.Screen);
        host.World.AddMonster(1, "Orc", 3, 0);
        await host.StartAsync();
        await HunterHost.WaitUntil(() => Tracker(host).Current.Monsters.Count == 1, "the visual-only track exists");

        host.Screen!.FailCaptures = true; // No more detection frames at all (as when the window loses the foreground).

        await HunterHost.WaitUntil(() => Tracker(host).Current.Monsters.Count == 0, "the stale visual track ages out by time");
        Assert.Equal(DetectionStatus.CaptureFailed, Detector(host).Current.Status);
    }

    // ---------------- Simulation data source ----------------

    [Fact]
    public async Task SimulationDataSource_FeedsTheWholeChain_WithoutAnyGame()
    {
        var input = new RecordingInputSender(new ScriptedWorld()); // Safety: no real SendInput even if a window appeared.
        await using var host = HunterHost.Create(
            new Dictionary<string, string?>
            {
                ["GameState:DataSource"] = "Simulation",
                ["GameState:PollingIntervalMilliseconds"] = "50",
                ["Hunting:TickIntervalMilliseconds"] = "50",
                ["Detection:Enabled"] = "false",
            },
            useGame: false,
            configure: services => services.AddSingleton<IInputSender>(input));
        await host.StartAsync();

        await HunterHost.WaitUntil(() => host.GameState.Current.Status == GameStateStatus.Ready, "the simulated game state is Ready");
        Assert.Contains(host.GameState.Current.Providers, p => p is { Kind: GameDataSourceKind.Simulation, IsAvailable: true });
        Assert.DoesNotContain(host.GameState.Current.Providers, p => p.Kind == GameDataSourceKind.Memory); // Never mixed with live data.
        await HunterHost.WaitUntil(() => Tracker(host).Current.Monsters.Count > 0, "simulated monsters are tracked");

        Assert.True(host.Session.Start().Accepted);
        await HunterHost.WaitUntil(
            () => host.Hunting.Current.State is HuntingState.Targeting or HuntingState.Attacking,
            "the hunt engages a simulated monster");
        Assert.NotNull(host.Hunting.Current.Target);

        // No game window exists, so the Automation Engine waits instead of sending input.
        await HunterHost.WaitUntil(() => host.Automation.Current.Status == AutomationStatus.WaitingForWindow, "automation waits for a game window");
        Assert.Equal(0, input.EventCount);
    }

    private sealed class DenyingMemoryProvider : IProcessMemoryProvider
    {
        public MemoryOpenResult Open(int processId) =>
            new(MemoryOpenStatus.AccessDenied, null, "Access is denied (simulated: e.g. an elevated or protected game).");
    }
}
