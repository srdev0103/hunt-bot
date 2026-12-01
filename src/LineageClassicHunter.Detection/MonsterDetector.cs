using System.Diagnostics;
using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Detection.Capture;
using LineageClassicHunter.Detection.Configuration;
using LineageClassicHunter.Detection.Vision;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenCvSharp;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace LineageClassicHunter.Detection;

/// <summary>
/// Default <see cref="IMonsterDetector"/>: capture the game client area → template matching → world projection.
/// </summary>
internal sealed partial class MonsterDetector : IMonsterDetector, IDisposable
{
    private readonly IWindowTracker _windowTracker;
    private readonly IGameStateProvider _gameState;
    private readonly IScreenCapture _capture;
    private readonly DetectionSettings _settings;
    private readonly ScreenProjection _projection;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MonsterDetector> _logger;
    private readonly Lazy<TemplateLibrary> _templates;
    private readonly Lock _sync = new();

    // Immutable snapshot published by reference: readers never wait for a running detection pass.
    private volatile DetectionSnapshot _current = DetectionSnapshot.Initial;
    private long _frameNumber;
    private bool _disposed;

    public MonsterDetector(
        IWindowTracker windowTracker,
        IGameStateProvider gameState,
        IScreenCapture capture,
        IOptions<DetectionSettings> settings,
        IOptions<ScreenProjection> projection,
        TimeProvider timeProvider,
        ILogger<MonsterDetector> logger)
        : this(windowTracker, gameState, capture, settings, projection, timeProvider, logger, AppContext.BaseDirectory)
    {
    }

    internal MonsterDetector(
        IWindowTracker windowTracker,
        IGameStateProvider gameState,
        IScreenCapture capture,
        IOptions<DetectionSettings> settings,
        IOptions<ScreenProjection> projection,
        TimeProvider timeProvider,
        ILogger<MonsterDetector> logger,
        string templateBaseDirectory)
    {
        ArgumentNullException.ThrowIfNull(windowTracker);
        ArgumentNullException.ThrowIfNull(gameState);
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(projection);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _windowTracker = windowTracker;
        _gameState = gameState;
        _capture = capture;
        _settings = settings.Value;
        _projection = projection.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _templates = new Lazy<TemplateLibrary>(() => LoadTemplates(templateBaseDirectory));
    }

    /// <summary>Lock-free: a detection pass (capture + matching) can take tens of milliseconds.</summary>
    public DetectionSnapshot Current => _current;

    public event EventHandler<DetectionChangedEventArgs>? Changed;

    public DetectionSnapshot Detect()
    {
        DetectionSnapshot previous;
        DetectionSnapshot next;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _current;
            next = Run();
            _current = next;
        }

        if (!next.Equals(previous))
        {
            Publish(previous, next);
        }

        return next;
    }

    /// <summary>Runs matching and projection on an already captured frame (BGR). Used by Detect and by tests.</summary>
    internal DetectionSnapshot Analyze(Mat frame, Abstractions.Geometry.ScreenRectangle clientArea)
    {
        var stopwatch = Stopwatch.StartNew();
        var templates = _templates.Value;

        using var prepared = new Mat();
        if (_settings.Grayscale && frame.Channels() > 1)
        {
            Cv2.CvtColor(frame, prepared, ColorConversionCodes.BGR2GRAY);
        }
        else
        {
            frame.CopyTo(prepared);
        }

        var matches = TemplateMatcher.Match(prepared, templates.Templates, _settings.MaxDetectionsPerTemplate, _settings.OverlapThreshold);
        var player = _gameState.Current.Player.Position;
        var detections = matches
            .Select(m => new MonsterDetection(
                m.Label,
                m.Bounds,
                Math.Round(m.Confidence, 4),
                _projection.BoxToWorld(m.Bounds, clientArea.Width, clientArea.Height, player)))
            .ToArray();

        var detail = player is null ? "Player position unknown: world positions are not estimated." : null;
        return new DetectionSnapshot(DetectionStatus.Ok, ++_frameNumber, _timeProvider.GetUtcNow(), detections, stopwatch.Elapsed, detail);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            if (_templates.IsValueCreated)
            {
                _templates.Value.Dispose();
            }
        }
    }

    private DetectionSnapshot Run()
    {
        if (!_settings.Enabled)
        {
            return Status(DetectionStatus.Disabled, "Detection is disabled in configuration.");
        }

        var templates = _templates.Value;
        if (templates.Templates.Count == 0)
        {
            var reason = templates.Errors.Count > 0 ? string.Join(' ', templates.Errors) : "No templates configured (Detection:Templates).";
            return Status(DetectionStatus.NotConfigured, reason);
        }

        var window = _windowTracker.Current.Window;
        if (_windowTracker.Current.Status != GameWindowStatus.Available || window is null)
        {
            return Status(DetectionStatus.NoWindow, "No game window.");
        }

        if (window.State == GameWindowState.Minimized)
        {
            return Status(DetectionStatus.NoWindow, "The game window is minimized.");
        }

        if (_settings.RequireForegroundWindow && !window.IsForeground)
        {
            return Status(DetectionStatus.NoWindow, "The game window is not in the foreground (screen capture would see other windows).");
        }

        try
        {
            using var frame = _capture.Capture(window.ClientBounds);
            if (frame is null || frame.Empty())
            {
                return Status(DetectionStatus.CaptureFailed, "Screen capture returned no image.");
            }

            return Analyze(frame, window.ClientBounds);
        }
        catch (Exception ex) when (ex is OpenCVException or OpenCvSharpException or ExternalException or InvalidOperationException)
        {
            return Status(DetectionStatus.Error, ex.Message);
        }
    }

    private DetectionSnapshot Status(DetectionStatus status, string detail) =>
        new(status, _frameNumber, _current.Timestamp, [], TimeSpan.Zero, detail);

    private TemplateLibrary LoadTemplates(string baseDirectory)
    {
        var library = TemplateLibrary.Load(_settings.Templates, _settings.Grayscale, baseDirectory);
        LogTemplatesLoaded(library.Templates.Count, _settings.Templates.Count);
        foreach (var error in library.Errors)
        {
            LogTemplateError(error);
        }

        return library;
    }

    private void Publish(DetectionSnapshot previous, DetectionSnapshot next)
    {
        if (previous.Status != next.Status)
        {
            LogStatusChanged(previous.Status.ToString(), next.Status.ToString(), next.Detail ?? string.Empty);
        }

        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        var args = new DetectionChangedEventArgs(previous, next);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<DetectionChangedEventArgs>>())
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Detection templates loaded: {Loaded}/{Configured}")]
    private partial void LogTemplatesLoaded(int loaded, int configured);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Error}")]
    private partial void LogTemplateError(string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Detection {Previous} -> {Current}: {Detail}")]
    private partial void LogStatusChanged(string previous, string current, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "A detection subscriber threw an exception")]
    private partial void LogSubscriberFailed(Exception exception);
}
