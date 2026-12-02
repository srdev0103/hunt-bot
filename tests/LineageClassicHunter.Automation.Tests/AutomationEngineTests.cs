using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Automation.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Automation.Tests;

/// <summary>
/// Geometry used below: client area 1024×768 at screen (100, 50), player at its centre (512, 384) and world (100, 100).
/// Isometric 64×32 tiles: one tile along world X = (+32, +16) pixels.
/// </summary>
public sealed class AutomationEngineTests : IDisposable
{
    private readonly FakeHuntingEngine _hunting = new();
    private readonly RecordingInput _input = new();
    private readonly FakeInputSender _sender = new();
    private readonly FakeWindowTracker _window = new();
    private readonly FakeGameState _gameState = new();
    private readonly FakeTracker _tracker = new();
    private readonly ManualTimeProvider _time = new();
    private AutomationEngine? _engine;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AutomationEngine Create(Action<AutomationSettings>? configure = null)
    {
        var settings = new AutomationSettings { MinInputIntervalMilliseconds = 100, AttackRepeatMilliseconds = 1000, MoveRepeatMilliseconds = 600, Keys = new AutomationKeys { Heal = "F5", Rest = "Insert" } };
        configure?.Invoke(settings);
        _engine = new AutomationEngine(_hunting, _input, _sender, _window, _gameState, _tracker, Options.Create(settings), Options.Create(new ScreenProjection()), _time, NullLogger<AutomationEngine>.Instance, enableWorker: false);
        _engine.Start();
        return _engine;
    }

    public void Dispose() => _engine?.Dispose();

    [Fact]
    public async Task Attack_ClicksTheMonstersBody()
    {
        var engine = Create();
        var orc = Monsters.At(101, 100);
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, orc);

        await engine.TickAsync(Ct);

        // Feet at client (512 + 32, 384 + 16) = (544, 400); body 20 px above; plus client origin (100, 50).
        Assert.Equal([new ScreenPoint(644, 430)], _input.Clicks);
        Assert.Equal(AutomationStatus.Executing, engine.Current.Status);
        Assert.Equal(1, engine.Current.InputsSent);
        Assert.Contains("Attack click", engine.Current.LastInput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Attack_RepeatsOnlyAfterTheRepeatInterval_AndFollowsTheTrackedPosition()
    {
        var engine = Create();
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100));
        await engine.TickAsync(Ct);

        _time.Advance(500);
        await engine.TickAsync(Ct);
        Assert.Single(_input.Clicks);

        _tracker.Current = new TrackingSnapshot(2, DateTimeOffset.UnixEpoch, [Monsters.At(100, 101)]); // The orc moved.
        _time.Advance(600);
        await engine.TickAsync(Ct);

        Assert.Equal(2, _input.Clicks.Count);
        Assert.Equal(new ScreenPoint(100 + 512 - 32, 50 + 384 + 16 - 20), _input.Clicks[1]);
    }

    [Fact]
    public async Task Approach_ClicksTheGroundShortOfTheMonster()
    {
        var engine = Create(s => s.ApproachStopShortTiles = 1);
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Approach, Monsters.At(105, 100));

        await engine.TickAsync(Ct);

        // Destination 4 tiles along X: (512 + 128, 384 + 64), no body offset.
        Assert.Equal([new ScreenPoint(740, 498)], _input.Clicks);
        Assert.Contains("Move click", engine.Current.LastInput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FarTargets_AreClampedInsideTheClientArea_AlongTheDirection()
    {
        var engine = Create(s => s.ClientMarginPixels = 30);
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Approach, Monsters.At(140, 100));

        await engine.TickAsync(Ct);

        var click = Assert.Single(_input.Clicks);
        Assert.InRange(click.X, 100 + 30, 100 + 1023 - 30);
        Assert.InRange(click.Y, 50 + 30, 50 + 767 - 30);
        Assert.True(click.X > 100 + 512 && click.Y > 50 + 384); // Still towards the lower right, where the target is.
    }

    [Fact]
    public async Task Search_PatrolsTheCornersOfASquareAroundTheStart()
    {
        var engine = Create(s => { s.SearchRadiusTiles = 2; s.SearchWaypointToleranceTiles = 0.5; });
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Search);

        await engine.TickAsync(Ct);
        // First corner (102, 98): offset (+4, 0) tiles in screen terms → (512 + 128, 384 + 0).
        Assert.Equal(new ScreenPoint(740, 434), _input.Clicks[^1]);

        _gameState.Current = FakeGameState.WithPlayerAt(new WorldPosition(102, 98, 4)); // Reached it.
        _time.Advance(700);
        await engine.TickAsync(Ct);
        Assert.Contains("waypoint 2/4", engine.Current.LastInput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Healing_PressesTheConfiguredKey_Repeatedly()
    {
        var engine = Create(s => s.HealRepeatMilliseconds = 3000);
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.UseHealing);

        await engine.TickAsync(Ct);
        _time.Advance(1000);
        await engine.TickAsync(Ct);
        _time.Advance(2500);
        await engine.TickAsync(Ct);

        Assert.Equal(["key 0x74", "key 0x74"], _input.Actions); // F5, twice in 3.5 s.
    }

    [Fact]
    public async Task UnconfiguredKey_IsSkipped_AndReported()
    {
        var engine = Create(s => s.Keys.Heal = string.Empty);
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.UseHealing);

        await engine.TickAsync(Ct);

        Assert.Empty(_input.Actions);
        Assert.Contains("Automation:Keys:Heal", engine.Current.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rest_PressesTheKeyOnce()
    {
        var engine = Create();
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Rest);

        await engine.TickAsync(Ct);
        _time.Advance(60_000);
        await engine.TickAsync(Ct);

        Assert.Equal(["key 0x2D"], _input.Actions);
    }

    [Theory]
    [InlineData("background")]
    [InlineData("minimized")]
    [InlineData("no window")]
    public async Task NoInput_UnlessTheGameWindowIsInFront(string situation)
    {
        var engine = Create();
        switch (situation)
        {
            case "background": _sender.ForegroundWindow = 0x99; break;
            case "minimized": _window.Current = FakeWindowTracker.Window(GameWindowState.Minimized); break;
            case "no window": _window.Current = new GameWindowSnapshot(GameWindowStatus.NotFound, null, null); break;
        }

        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100));
        await engine.TickAsync(Ct);

        Assert.Empty(_input.Actions);
        Assert.Equal(AutomationStatus.WaitingForWindow, engine.Current.Status);
    }

    [Fact]
    public async Task Halt_StopsAllFurtherInput()
    {
        var engine = Create();
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100));
        await engine.TickAsync(Ct);

        _hunting.Issue(HuntingCommandKind.Halt, DecisionAction.Wait);
        _time.Advance(5000);
        await engine.TickAsync(Ct);

        Assert.Single(_input.Clicks);
        Assert.Equal(AutomationStatus.Halted, engine.Current.Status);
        Assert.Null(engine.Current.Command);
    }

    [Fact]
    public async Task Halt_CancelsAClickInProgress_AndTheButtonIsReleased()
    {
        var engine = Create();
        _input.BlockClicks = true;
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100));

        var tick = engine.TickAsync(Ct);
        await _input.ClickEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        _hunting.Issue(HuntingCommandKind.Halt, DecisionAction.Wait);
        await tick.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal("released", _input.Actions[^1]);
        Assert.Equal(AutomationStatus.Halted, engine.Current.Status);
    }

    [Fact]
    public async Task HaltArrivingJustAfterAnInputCompleted_LeavesTheStatusHalted()
    {
        var engine = Create();
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100));
        _input.AfterInput = () => _hunting.Issue(HuntingCommandKind.Halt, DecisionAction.Wait); // Stop pressed meanwhile.

        await engine.TickAsync(Ct);

        Assert.Equal(AutomationStatus.Halted, engine.Current.Status); // Not "Executing" with no command.
        Assert.Null(engine.Current.Command);
        Assert.Equal(1, engine.Current.InputsSent); // The input that did go out is still counted.
        Assert.Contains("Attack click", engine.Current.LastInput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StopArrivingJustAfterAKeyPress_LeavesTheStatusHalted()
    {
        var engine = Create();
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.UseHealing);
        _input.AfterInput = () => engine.Halt("Automation stopped.");

        await engine.TickAsync(Ct);

        Assert.Equal(AutomationStatus.Halted, engine.Current.Status);
        Assert.Equal(1, engine.Current.InputsSent);
    }

    [Fact]
    public async Task ALateOlderExecuteCommand_AfterAHalt_IsIgnored_SoNoInputIsSent()
    {
        var engine = Create();
        _hunting.Issue(HuntingCommandKind.Halt, DecisionAction.Wait, sequence: 6); // Pause, committed after...
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100), sequence: 5); // ...this tick, delivered late.

        await engine.TickAsync(Ct);

        Assert.Empty(_input.Clicks);
        Assert.Equal(AutomationStatus.Halted, engine.Current.Status);
        Assert.Null(engine.Current.Command);

        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100), sequence: 7); // After Resume: newer.
        await engine.TickAsync(Ct);
        Assert.Single(_input.Clicks);
    }

    [Fact]
    public async Task ADirectHalt_AlsoSupersedesEveryCommandIssuedBeforeIt()
    {
        var engine = Create();
        _hunting.Current = HuntingSnapshot.Initial with { Sequence = 9 }; // The engine is already at sequence 9 (paused).

        engine.Halt("Paused.");
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100), sequence: 8); // Late.
        await engine.TickAsync(Ct);

        Assert.Empty(_input.Clicks);
        Assert.Equal(AutomationStatus.Halted, engine.Current.Status);
    }

    [Fact]
    public async Task NewCommand_SupersedesTheOldOneImmediately()
    {
        var engine = Create();
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100));
        await engine.TickAsync(Ct);

        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.UseHealing);
        _time.Advance(150);
        await engine.TickAsync(Ct);

        Assert.Equal("key 0x74", _input.Actions[^1]);
    }

    [Fact]
    public async Task MinimumInputInterval_IsRespectedAcrossCommands()
    {
        var engine = Create(s => s.MinInputIntervalMilliseconds = 500);
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100));
        await engine.TickAsync(Ct);

        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.UseHealing);
        _time.Advance(100);
        await engine.TickAsync(Ct);
        Assert.Single(_input.Actions);

        _time.Advance(450);
        await engine.TickAsync(Ct);
        Assert.Equal(2, _input.Actions.Count);
    }

    [Fact]
    public async Task BlockedInput_IsReportedAsFaulted_AndRetriedAfterTheBackOff()
    {
        var engine = Create(s => s.FaultBackoffSeconds = 2);
        _input.Throw = new InputBlockedException("blocked: run as administrator");
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100));

        await engine.TickAsync(Ct);
        Assert.Equal(AutomationStatus.Faulted, engine.Current.Status);
        Assert.Contains("administrator", engine.Current.Detail, StringComparison.Ordinal);

        _input.Throw = null;
        _time.Advance(1000);
        await engine.TickAsync(Ct);
        Assert.Empty(_input.Clicks); // Still backing off.

        _time.Advance(1500);
        await engine.TickAsync(Ct);
        Assert.Single(_input.Clicks);
    }

    [Fact]
    public async Task TargetOnAnotherMap_IsNotClicked()
    {
        var engine = Create();
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100, map: 9));

        await engine.TickAsync(Ct);

        Assert.Empty(_input.Clicks);
        Assert.Contains("unknown", engine.Current.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Disabled_NeverSendsInput()
    {
        var engine = Create(s => s.Enabled = false);
        _hunting.Issue(HuntingCommandKind.Execute, DecisionAction.Attack, Monsters.At(101, 100));

        await engine.TickAsync(Ct);

        Assert.Empty(_input.Actions);
        Assert.Equal(AutomationStatus.Disabled, engine.Current.Status);
    }

    [Fact]
    public async Task Stop_UnsubscribesAndHalts()
    {
        var engine = Create();
        Assert.True(_hunting.HasCommandSubscribers);

        await engine.StopAsync(Ct);

        Assert.False(_hunting.HasCommandSubscribers);
        Assert.Equal(AutomationStatus.Halted, engine.Current.Status);
    }
}
