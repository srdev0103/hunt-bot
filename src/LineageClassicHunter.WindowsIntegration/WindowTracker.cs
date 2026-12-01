using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.WindowsIntegration.Configuration;
using LineageClassicHunter.WindowsIntegration.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.WindowsIntegration;

/// <summary>
/// Default <see cref="IWindowTracker"/>. Tracks the main top-level window of the process
/// currently selected by <see cref="IProcessMonitor"/>.
/// </summary>
internal sealed partial class WindowTracker : IWindowTracker
{
    private readonly INativeWindowApi _api;
    private readonly IProcessMonitor _processMonitor;
    private readonly ILogger<WindowTracker> _logger;
    private readonly string? _classNameFilter;
    private readonly string? _titleFilter;
    private readonly Lock _sync = new();
    private GameWindowSnapshot _current = GameWindowSnapshot.Initial;
    private nint _trackedHandle;

    public WindowTracker(
        INativeWindowApi api,
        IProcessMonitor processMonitor,
        IOptions<WindowsIntegrationSettings> settings,
        ILogger<WindowTracker> logger)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(processMonitor);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        _api = api;
        _processMonitor = processMonitor;
        _logger = logger;
        _classNameFilter = string.IsNullOrWhiteSpace(settings.Value.WindowClassName) ? null : settings.Value.WindowClassName.Trim();
        _titleFilter = string.IsNullOrWhiteSpace(settings.Value.WindowTitleContains) ? null : settings.Value.WindowTitleContains.Trim();
    }

    public GameWindowSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event EventHandler<GameWindowChangedEventArgs>? Changed;

    public GameWindowSnapshot Refresh()
    {
        GameWindowSnapshot previous;
        GameWindowSnapshot next;
        lock (_sync)
        {
            previous = _current;
            next = Evaluate(previous);
            _current = next;
        }

        Publish(previous, next);
        return next;
    }

    private GameWindowSnapshot Evaluate(GameWindowSnapshot previous)
    {
        var process = _processMonitor.Current;
        if (process.Status != GameProcessStatus.Running || process.Process is null)
        {
            _trackedHandle = 0;
            return new GameWindowSnapshot(GameWindowStatus.NoProcess, null, "No game process is selected.");
        }

        try
        {
            var processId = process.Process.ProcessId;
            var candidates = _api.GetTopLevelWindows(processId)
                .Select(_api.GetWindowInfo)
                .OfType<NativeWindowInfo>()
                .Where(IsCandidate)
                .ToList();

            if (candidates.Count == 0)
            {
                _trackedHandle = 0;
                return new GameWindowSnapshot(GameWindowStatus.NotFound, null, $"No matching top-level window for process {processId}.");
            }

            // Stay on the tracked window while it is still valid; otherwise choose the largest (ties: lowest handle).
            var chosen = candidates.FirstOrDefault(c => c.Handle == _trackedHandle)
                ?? candidates.OrderByDescending(c => c.WindowBounds.Area).ThenBy(c => (long)c.Handle).First();
            _trackedHandle = chosen.Handle;

            return new GameWindowSnapshot(GameWindowStatus.Available, ToGameWindowInfo(chosen, _api.GetForegroundWindow()), null);
        }
        catch (Exception ex)
        {
            if (previous.Status != GameWindowStatus.Error)
            {
                LogRefreshFailed(ex);
            }

            _trackedHandle = 0;
            return new GameWindowSnapshot(GameWindowStatus.Error, null, ex.Message);
        }
    }

    private bool IsCandidate(NativeWindowInfo window) =>
        window.IsVisible
        && !window.HasOwner
        && !window.IsToolWindow
        && (_classNameFilter is null || string.Equals(window.ClassName, _classNameFilter, StringComparison.OrdinalIgnoreCase))
        && (_titleFilter is null || window.Title.Contains(_titleFilter, StringComparison.OrdinalIgnoreCase));

    private static GameWindowInfo ToGameWindowInfo(NativeWindowInfo window, nint foreground) => new(
        window.Handle,
        window.ProcessId,
        window.Title,
        window.ClassName,
        window.WindowBounds,
        window.ClientBounds,
        window.Dpi,
        window.IsMinimized ? GameWindowState.Minimized : window.IsMaximized ? GameWindowState.Maximized : GameWindowState.Normal,
        window.IsVisible,
        window.Handle == foreground,
        !window.IsHung);

    private void Publish(GameWindowSnapshot previous, GameWindowSnapshot next)
    {
        if (previous.Equals(next))
        {
            return;
        }

        if (previous.Status != next.Status || previous.Window?.Handle != next.Window?.Handle)
        {
            LogStatusChanged(previous.Status.ToString(), next.Status.ToString(), Describe(next));
        }
        else
        {
            LogWindowUpdated(Describe(next));
        }

        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        var args = new GameWindowChangedEventArgs(previous, next);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<GameWindowChangedEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                LogSubscriberFailed(ex);
            }
        }
    }

    private static string Describe(GameWindowSnapshot snapshot) => snapshot.Window is { } w
        ? $"'{w.Title}' [{w.ClassName}] client {w.ClientBounds.Width}x{w.ClientBounds.Height} at ({w.ClientBounds.X},{w.ClientBounds.Y}), {w.State}, DPI {w.Dpi}" +
          (w.IsForeground ? ", foreground" : string.Empty) + (w.IsResponding ? string.Empty : ", not responding")
        : snapshot.Detail ?? string.Empty;

    [LoggerMessage(Level = LogLevel.Information, Message = "Game window {Previous} -> {Current}: {Description}")]
    private partial void LogStatusChanged(string previous, string current, string description);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Game window updated: {Description}")]
    private partial void LogWindowUpdated(string description);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Game window tracking failed")]
    private partial void LogRefreshFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A game window status subscriber threw an exception")]
    private partial void LogSubscriberFailed(Exception exception);
}
