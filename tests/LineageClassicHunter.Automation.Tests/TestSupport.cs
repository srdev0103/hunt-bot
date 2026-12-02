using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Automation.Input;

using GameStateModel = LineageClassicHunter.Abstractions.GameState.GameState;

namespace LineageClassicHunter.Automation.Tests;

internal sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(double milliseconds) => _now = _now.AddMilliseconds(milliseconds);
}

internal sealed class FakeHuntingEngine : IHuntingEngine
{
    public HuntingSnapshot Current { get; set; } = HuntingSnapshot.Initial;

    public List<string> Calls { get; } = [];

    public event EventHandler<HuntingChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public event EventHandler<HuntingCommandEventArgs>? CommandIssued;

    public bool HasCommandSubscribers => CommandIssued is not null;

    public void Issue(HuntingCommandKind kind, DecisionAction action, TrackedMonster? target = null, long sequence = 0) =>
        CommandIssued?.Invoke(this, new HuntingCommandEventArgs(new HuntingCommand(kind, action, target, $"{kind} {action}", DateTimeOffset.UnixEpoch, sequence)));

    public HuntingCommandResult Start()
    {
        Calls.Add("Start");
        return HuntingCommandResult.Ok("Hunting started.");
    }

    public HuntingCommandResult Pause()
    {
        Calls.Add("Pause");
        return HuntingCommandResult.Ok("Paused.");
    }

    public HuntingCommandResult Resume()
    {
        Calls.Add("Resume");
        return HuntingCommandResult.Ok("Resumed.");
    }

    public Task<HuntingCommandResult> StopAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Stop");
        return Task.FromResult(HuntingCommandResult.Ok("Stopped."));
    }
}

/// <summary>Records input instead of sending it. Optionally blocks inside a click until cancelled, or throws.</summary>
internal sealed class RecordingInput : IInputController
{
    public List<string> Actions { get; } = [];

    public List<ScreenPoint> Clicks { get; } = [];

    public bool BlockClicks { get; set; }

    public TaskCompletionSource ClickEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public InputBlockedException? Throw { get; set; }

    /// <summary>Called after an input completed (e.g. to let a Halt arrive between the input and its bookkeeping).</summary>
    public Action? AfterInput { get; set; }

    public Task MoveToAsync(ScreenPoint point, CancellationToken cancellationToken)
    {
        Actions.Add($"move {point.X},{point.Y}");
        return Task.CompletedTask;
    }

    public async Task ClickAsync(ScreenPoint point, MouseButton button, TimeSpan hold, CancellationToken cancellationToken)
    {
        if (Throw is not null)
        {
            throw Throw;
        }

        Clicks.Add(point);
        Actions.Add($"click {point.X},{point.Y}");
        if (BlockClicks)
        {
            ClickEntered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                Actions.Add("released");
            }
        }

        AfterInput?.Invoke();
    }

    public Task PressKeyAsync(int virtualKey, TimeSpan hold, CancellationToken cancellationToken)
    {
        Actions.Add($"key 0x{virtualKey:X2}");
        AfterInput?.Invoke();
        return Task.CompletedTask;
    }
}

/// <summary>Captures raw SendInput events.</summary>
internal sealed class FakeInputSender : IInputSender
{
    public ScreenRectangle VirtualScreen { get; set; } = new(0, 0, 1920, 1080);

    public nint ForegroundWindow { get; set; } = 0x10;

    public List<NativeInput.Input[]> Sent { get; } = [];

    public int? AcceptOnly { get; set; }

    public (int Accepted, int Error) Send(NativeInput.Input[] inputs)
    {
        Sent.Add(inputs);
        var accepted = Math.Min(AcceptOnly ?? inputs.Length, inputs.Length);
        return (accepted, accepted == inputs.Length ? 0 : 5);
    }

    public ushort ScanCodeOf(int virtualKey) => (ushort)(virtualKey + 0x100);
}

internal sealed class FakeWindowTracker : IWindowTracker
{
    public static readonly ScreenRectangle Client = new(100, 50, 1024, 768);

    public GameWindowSnapshot Current { get; set; } = Window();

    public event EventHandler<GameWindowChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public static GameWindowSnapshot Window(GameWindowState state = GameWindowState.Normal) =>
        new(GameWindowStatus.Available, new GameWindowInfo(0x10, 1, "Game", "Cls", new ScreenRectangle(92, 19, 1040, 807), Client, 96, state, true, true, true), null);

    public GameWindowSnapshot Refresh() => Current;
}

internal sealed class FakeGameState : IGameStateProvider
{
    public GameStateModel Current { get; set; } = WithPlayerAt(new WorldPosition(100, 100, 4));

    public event EventHandler<GameStateChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public static GameStateModel WithPlayerAt(WorldPosition position) =>
        GameStateModel.Initial with { Sequence = 1, Status = GameStateStatus.Ready, Player = new PlayerState { Hp = 100, MaxHp = 100, Position = position } };

    public GameStateModel Refresh() => Current;
}

internal sealed class FakeTracker : IMonsterTracker
{
    public TrackingSnapshot Current { get; set; } = TrackingSnapshot.Initial;

    public event EventHandler<TrackingChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public TrackingSnapshot Update() => Current;
}

internal static class Monsters
{
    public static TrackedMonster At(double x, double y, long id = 1, int map = 4) =>
        new(id, id, "Orc", new WorldPosition(x, y, map), WorldVelocity.Zero, 1, true, TrackSources.GameState, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 0, 1);
}
