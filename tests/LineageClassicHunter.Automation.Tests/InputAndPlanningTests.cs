using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Automation.Configuration;
using LineageClassicHunter.Automation.DependencyInjection;
using LineageClassicHunter.Automation.Execution;
using LineageClassicHunter.Automation.Input;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Automation.Tests;

public sealed class Win32InputControllerTests
{
    private readonly FakeInputSender _sender = new();

    private Win32InputController Create() => new(_sender, TimeProvider.System);

    [Fact]
    public void InputStruct_HasTheWin32Layout()
    {
        Assert.Equal(Environment.Is64BitProcess ? 40 : 28, Marshal.SizeOf<NativeInput.Input>());
    }

    [Fact]
    public async Task Click_SendsAbsoluteMoveAndDown_ThenUp()
    {
        await Create().ClickAsync(new ScreenPoint(960, 540), MouseButton.Left, TimeSpan.Zero, TestContext.Current.CancellationToken);

        Assert.Equal(2, _sender.Sent.Count);
        var (move, down) = (_sender.Sent[0][0].Data.Mouse, _sender.Sent[0][1].Data.Mouse);
        Assert.Equal(NativeInput.MouseMove | NativeInput.MouseAbsolute | NativeInput.MouseVirtualDesk, move.Flags);
        Assert.Equal((int)Math.Round(960 * 65535.0 / 1919), move.Dx);
        Assert.Equal((int)Math.Round(540 * 65535.0 / 1079), move.Dy);
        Assert.Equal(NativeInput.MouseLeftDown, down.Flags);
        Assert.Equal(NativeInput.MouseLeftUp, _sender.Sent[1][0].Data.Mouse.Flags);
    }

    [Fact]
    public async Task Click_OnASecondMonitor_UsesVirtualDesktopCoordinates()
    {
        _sender.VirtualScreen = new ScreenRectangle(-1920, 0, 3840, 1080);

        await Create().ClickAsync(new ScreenPoint(-1920, 0), MouseButton.Right, TimeSpan.Zero, TestContext.Current.CancellationToken);

        Assert.Equal(0, _sender.Sent[0][0].Data.Mouse.Dx);
        Assert.Equal(NativeInput.MouseRightDown, _sender.Sent[0][1].Data.Mouse.Flags);
    }

    [Fact]
    public async Task CancelledHold_StillReleasesTheButton()
    {
        using var cts = new CancellationTokenSource();
        var click = Create().ClickAsync(new ScreenPoint(10, 10), MouseButton.Left, TimeSpan.FromSeconds(30), cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => click);
        Assert.Equal(NativeInput.MouseLeftUp, _sender.Sent[^1][0].Data.Mouse.Flags);
    }

    [Theory]
    [InlineData(0x74, false)] // F5
    [InlineData(0x2D, true)]  // Insert (extended)
    public async Task Key_IsSentByScanCode_DownThenUp(int virtualKey, bool extended)
    {
        await Create().PressKeyAsync(virtualKey, TimeSpan.Zero, TestContext.Current.CancellationToken);

        var down = _sender.Sent[0][0].Data.Keyboard;
        var up = _sender.Sent[1][0].Data.Keyboard;
        var expectedFlags = NativeInput.KeyScanCode | (extended ? NativeInput.KeyExtended : 0);
        Assert.Equal((ushort)(virtualKey + 0x100), down.ScanCode);
        Assert.Equal(expectedFlags, down.Flags);
        Assert.Equal(expectedFlags | NativeInput.KeyUp, up.Flags);
    }

    [Fact]
    public async Task RejectedInput_ThrowsInputBlocked_WithAnExplanation()
    {
        _sender.AcceptOnly = 0;

        var ex = await Assert.ThrowsAsync<InputBlockedException>(() => Create().MoveToAsync(new ScreenPoint(1, 1), TestContext.Current.CancellationToken));

        Assert.Contains("administrator", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RealSendInput_AcceptsAHarmlessZeroMove()
    {
        // A relative mouse move of (0, 0): proves the struct layout is accepted by Windows without moving anything.
        var zeroMove = new NativeInput.Input { Type = NativeInput.InputMouse, Data = new NativeInput.InputUnion { Mouse = new NativeInput.MouseInput { Flags = NativeInput.MouseMove } } };

        var (accepted, error) = new Win32InputSender().Send([zeroMove]);

        Assert.True(accepted == 1, $"SendInput rejected the event (Win32 error {error}).");
    }
}

public sealed class VirtualKeysTests
{
    [Theory]
    [InlineData("F1", 0x70)]
    [InlineData("f12", 0x7B)]
    [InlineData("F24", 0x87)]
    [InlineData("q", 0x51)]
    [InlineData("7", 0x37)]
    [InlineData("Space", 0x20)]
    [InlineData("NumPad3", 0x63)]
    [InlineData("Insert", 0x2D)]
    [InlineData(" Esc ", 0x1B)]
    public void KnownNames(string name, int expected)
    {
        Assert.True(VirtualKeys.TryParse(name, out var key));
        Assert.Equal(expected, key);
    }

    [Theory]
    [InlineData("")]
    [InlineData("F25")]
    [InlineData("F0")]
    [InlineData("Hyper")]
    [InlineData("NumPadX")]
    public void UnknownNames(string name)
    {
        Assert.False(VirtualKeys.TryParse(name, out _));
    }
}

public sealed class ClickPlannerAndProjectionTests
{
    private static readonly ScreenRectangle Client = new(0, 0, 1000, 800);
    private static readonly WorldPosition Player = new(50, 50, 1);

    [Theory]
    [InlineData(ProjectionMode.Isometric, 53.5, 48.25)]
    [InlineData(ProjectionMode.Linear, 47.25, 52)]
    public void ScreenAndWorld_RoundTrip(ProjectionMode mode, double x, double y)
    {
        var projection = new ScreenProjection { Mode = mode };
        var target = new WorldPosition(x, y, 1);

        var client = projection.WorldToClient(target, Player, Client.Width, Client.Height)!.Value;
        var back = projection.BoxToWorld(new ScreenRectangle((int)Math.Round(client.X) - 50, (int)Math.Round(client.Y) - 90, 100, 100), Client.Width, Client.Height, Player)!.Value;

        Assert.Equal(target.X, back.X, 1);
        Assert.Equal(target.Y, back.Y, 1);
    }

    [Fact]
    public void PointsInside_AreUnchanged_PointsOutside_ArePulledBackAlongTheRay()
    {
        var projection = new ScreenProjection();

        Assert.Equal(new ScreenPoint(600, 450), ClickPlanner.ToScreen(600, 450, Client, projection, 10));

        var pulled = ClickPlanner.ToScreen(2500, 400, Client, projection, 10); // Far right, level with the player.
        Assert.Equal(new ScreenPoint(989, 400), pulled);
    }

    [Fact]
    public void OtherMap_HasNoClickPoint()
    {
        Assert.Null(ClickPlanner.TargetPoint(new WorldPosition(51, 50, 2), Player, Client, new ScreenProjection(), 20, 10));
    }

    [Fact]
    public void ApproachPoint_WhenAlreadyClose_ClicksThePlayersOwnSpot()
    {
        var point = ClickPlanner.ApproachPoint(new WorldPosition(50.5, 50, 1), Player, Client, new ScreenProjection(), 1, 10);

        Assert.Equal(new ScreenPoint(500, 400), point);
    }

    [Fact]
    public void Projection_Validation()
    {
        Assert.Empty(new ScreenProjection().Validate());
        Assert.NotEmpty(new ScreenProjection { TileWidth = 0 }.Validate());
        Assert.NotEmpty(new ScreenProjection { FootRatio = 1.5 }.Validate());
    }
}

public sealed class SessionControllerAndRegistrationTests
{
    private static AutomationEngine Engine(FakeHuntingEngine hunting, bool enabled = true) =>
        new(hunting, new RecordingInput(), new FakeInputSender(), new FakeWindowTracker(), new FakeGameState(), new FakeTracker(),
            Options.Create(new AutomationSettings { Enabled = enabled }), Options.Create(new ScreenProjection()), TimeProvider.System, NullLogger<AutomationEngine>.Instance, enableWorker: false);

    [Fact]
    public async Task SessionController_DelegatesToHunting_AndHaltsInputOnPauseAndStop()
    {
        var hunting = new FakeHuntingEngine();
        using var automation = Engine(hunting);
        automation.Start();
        var session = new HuntingSessionController(hunting, automation);

        Assert.True(session.Start().Accepted);
        hunting.Issue(HuntingCommandKind.Execute, Abstractions.Decision.DecisionAction.Search);
        Assert.Equal(AutomationStatus.Executing, automation.Current.Status);

        session.Pause();
        Assert.Equal(AutomationStatus.Halted, automation.Current.Status);
        session.Resume();
        await session.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["Start", "Pause", "Resume", "Stop"], hunting.Calls);
        Assert.Equal(AutomationStatus.Halted, automation.Current.Status);
    }

    [Fact]
    public void SessionController_WarnsWhenAutomationIsDisabled()
    {
        var hunting = new FakeHuntingEngine();
        using var automation = Engine(hunting, enabled: false);

        var result = new HuntingSessionController(hunting, automation).Start();

        Assert.Contains("no input will be sent", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispose_IsIdempotent_AndLaterCallsAreIgnored()
    {
        var hunting = new FakeHuntingEngine();
        var automation = Engine(hunting);
        automation.Start();

        automation.Dispose();
        automation.Dispose(); // The container can dispose the same instance twice.
        automation.Halt("after dispose");
        hunting.Issue(HuntingCommandKind.Execute, Abstractions.Decision.DecisionAction.Search);
    }

    [Fact]
    public async Task Module_StartsAndStopsTheEngine()
    {
        var hunting = new FakeHuntingEngine();
        using var automation = Engine(hunting);
        var module = new AutomationModule(automation);

        await module.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.True(hunting.HasCommandSubscribers);
        await module.ShutdownAsync(TestContext.Current.CancellationToken);
        Assert.False(hunting.HasCommandSubscribers);
        Assert.Equal(("Automation", 900), (module.Name, module.Order));
    }

    [Fact]
    public void Registration_ProvidesTheEngineAndController_AndValidatesSettings()
    {
        ServiceProvider Build(params (string Key, string Value)[] values)
        {
            var services = new ServiceCollection().AddLogging();
            services.AddSingleton<IHuntingEngine>(new FakeHuntingEngine());
            services.AddSingleton<IWindowTracker>(new FakeWindowTracker());
            services.AddSingleton<IGameStateProvider>(new FakeGameState());
            services.AddSingleton<IMonsterTracker>(new FakeTracker());
            services.AddAutomation(new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build());
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        }

        using (var provider = Build())
        {
            Assert.IsType<Win32InputController>(provider.GetRequiredService<IInputController>());
            Assert.IsType<AutomationEngine>(provider.GetRequiredService<IAutomationEngine>());
            Assert.IsType<HuntingSessionController>(provider.GetRequiredService<IHuntingSessionController>());
            Assert.Single(provider.GetServices<IApplicationModule>());
            Assert.Empty(provider.GetRequiredService<IOptions<ScreenProjection>>().Value.Validate());
        }

        using (var invalidKey = Build(("Automation:Keys:Heal", "NotAKey")))
        {
            Assert.Throws<OptionsValidationException>(() => invalidKey.GetRequiredService<IOptions<AutomationSettings>>().Value);
        }

        using var invalidProjection = Build(("ScreenProjection:TileHeight", "0"));
        Assert.Throws<OptionsValidationException>(() => invalidProjection.GetRequiredService<IOptions<ScreenProjection>>().Value);
    }
}
