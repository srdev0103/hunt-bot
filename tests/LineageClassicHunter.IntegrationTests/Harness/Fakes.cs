using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Threading;
using LineageClassicHunter.Automation.Input;

namespace LineageClassicHunter.IntegrationTests.Harness;

/// <summary>The game window, as Windows Integration would report it (replaces the real window tracker).</summary>
internal sealed class FakeGameWindow : IWindowTracker
{
    public const nint Handle = 0x5150;
    public const int ProcessId = 4242;
    public static readonly ScreenRectangle Client = new(200, 100, 1024, 768);

    public GameWindowSnapshot Current { get; } = new(
        GameWindowStatus.Available,
        new GameWindowInfo(Handle, ProcessId, "Lineage", "LineageWnd", new ScreenRectangle(192, 69, 1040, 807), Client, 96,
            GameWindowState.Normal, true, true, true),
        null);

    public event EventHandler<GameWindowChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public GameWindowSnapshot Refresh() => Current;
}

/// <summary>
/// Stands in for Windows' input queue: receives the raw SendInput events produced by the real input controller,
/// decodes them and forwards clicks and key presses to the <see cref="ScriptedWorld"/>. Nothing reaches Windows.
/// </summary>
internal sealed class RecordingInputSender(ScriptedWorld world) : IInputSender
{
    private readonly Lock _sync = new();
    private readonly List<ScreenPoint> _clicks = [];
    private readonly List<ushort> _keys = [];
    private ScreenPoint _cursor;
    private int _events;
    private bool _blocked;
    private nint _foreground = FakeGameWindow.Handle;

    public ScreenRectangle VirtualScreen { get; } = new(0, 0, 1920, 1080);

    public nint ForegroundWindow
    {
        get { lock (_sync) { return _foreground; } }
        set { lock (_sync) { _foreground = value; } }
    }

    /// <summary>When true, Windows "rejects" every event (as with an elevated game).</summary>
    public bool Blocked
    {
        get { lock (_sync) { return _blocked; } }
        set { lock (_sync) { _blocked = value; } }
    }

    public int EventCount
    {
        get { lock (_sync) { return _events; } }
    }

    public IReadOnlyList<ScreenPoint> Clicks
    {
        get { lock (_sync) { return [.. _clicks]; } }
    }

    public IReadOnlyList<ushort> Keys
    {
        get { lock (_sync) { return [.. _keys]; } }
    }

    /// <summary>Raised for every accepted event batch, with the time it arrived.</summary>
    public event Action<DateTimeOffset>? Received;

    public ushort ScanCodeOf(int virtualKey) => (ushort)(virtualKey + 0x100);

    public (int Accepted, int Error) Send(NativeInput.Input[] inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        var clicks = new List<ScreenPoint>();
        var keys = new List<ushort>();
        lock (_sync)
        {
            if (_blocked)
            {
                return (0, 5); // ERROR_ACCESS_DENIED
            }

            foreach (var input in inputs)
            {
                _events++;
                if (input.Type == NativeInput.InputMouse)
                {
                    var mouse = input.Data.Mouse;
                    if ((mouse.Flags & NativeInput.MouseAbsolute) != 0)
                    {
                        _cursor = new ScreenPoint(
                            VirtualScreen.X + (int)Math.Round(mouse.Dx * (VirtualScreen.Width - 1) / 65535.0),
                            VirtualScreen.Y + (int)Math.Round(mouse.Dy * (VirtualScreen.Height - 1) / 65535.0));
                    }

                    if ((mouse.Flags & NativeInput.MouseLeftDown) != 0)
                    {
                        _clicks.Add(_cursor);
                        clicks.Add(_cursor);
                    }
                }
                else if ((input.Data.Keyboard.Flags & NativeInput.KeyUp) == 0)
                {
                    _keys.Add(input.Data.Keyboard.ScanCode);
                    keys.Add(input.Data.Keyboard.ScanCode);
                }
            }
        }

        // The "game" reacts outside the sender's lock.
        clicks.ForEach(world.OnLeftClick);
        keys.ForEach(world.OnKeyDown);
        Received?.Invoke(DateTimeOffset.UtcNow);
        return (inputs.Length, 0);
    }
}

/// <summary>
/// Runs dashboard updates immediately, one at a time, like the single UI thread would (there is no WPF dispatcher here).
/// </summary>
internal sealed class SerializingUiDispatcher : IUiDispatcher
{
    private readonly Lock _uiThread = new();

    public void Post(Action action)
    {
        lock (_uiThread)
        {
            action();
        }
    }

    /// <summary>Reads view-model state without racing an update.</summary>
    public T Read<T>(Func<T> read)
    {
        lock (_uiThread)
        {
            return read();
        }
    }
}
