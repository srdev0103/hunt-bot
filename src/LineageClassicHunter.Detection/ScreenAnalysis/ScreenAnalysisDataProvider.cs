using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Detection.Capture;
using LineageClassicHunter.Detection.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenCvSharp;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace LineageClassicHunter.Detection.ScreenAnalysis;

/// <summary>
/// Supplementary game-state data read from the screen (spec 2.1.D, 4 Module 4): the player's HP/MP bars and the death
/// indicator. A <see cref="IScreenAnalysisDataProvider"/> with a low priority, so memory data (when available) wins.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Bars are supplied as percentages: <c>Hp</c> = 0–100 with <c>MaxHp</c> = 100 (and the same for MP). The Game
/// State Provider takes HP/MaxHp as a pair from one provider, so a percentage is never mixed with memory values.</item>
/// <item>A detected <c>Player.Dead</c> indicator supplies HP 0 / 100.</item>
/// <item><see cref="Collect"/> returns the latest analysis (fast, as the contract requires); <see cref="Refresh"/> captures
/// and analyses, driven by <see cref="ScreenAnalysisModule"/>.</item>
/// <item>No dependency on the Game State Provider (which collects this provider): no cycle (D27).</item>
/// </list>
/// </remarks>
internal sealed partial class ScreenAnalysisDataProvider : IScreenAnalysisDataProvider, IDisposable
{
    public const int DefaultPriority = 50;
    public const int PercentScale = 100;

    private readonly IWindowTracker _windowTracker;
    private readonly IScreenCapture _capture;
    private readonly ScreenAnalysisSettings _settings;
    private readonly ILogger<ScreenAnalysisDataProvider> _logger;
    private readonly Lazy<ScreenAnalyzer> _analyzer;
    private readonly Lock _sync = new();
    private volatile GameStateContribution _current;
    private TimeSpan _lastAnalysis;
    private bool _disposed;

    public ScreenAnalysisDataProvider(
        IWindowTracker windowTracker,
        IScreenCapture capture,
        IOptions<ScreenAnalysisSettings> settings,
        ILogger<ScreenAnalysisDataProvider> logger)
        : this(windowTracker, capture, settings, logger, AppContext.BaseDirectory)
    {
    }

    internal ScreenAnalysisDataProvider(
        IWindowTracker windowTracker,
        IScreenCapture capture,
        IOptions<ScreenAnalysisSettings> settings,
        ILogger<ScreenAnalysisDataProvider> logger,
        string templateBaseDirectory)
    {
        ArgumentNullException.ThrowIfNull(windowTracker);
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        _windowTracker = windowTracker;
        _capture = capture;
        _settings = settings.Value;
        _logger = logger;
        _analyzer = new Lazy<ScreenAnalyzer>(() => new ScreenAnalyzer(_settings, templateBaseDirectory));
        _current = Unavailable(Initial());
    }

    public string Name => "Screen analysis";

    public GameDataSourceKind Kind => GameDataSourceKind.ScreenAnalysis;

    public int Priority => DefaultPriority;

    /// <summary>Duration of the last analysis (Module 10 performance monitoring).</summary>
    public TimeSpan LastAnalysis
    {
        get { lock (_sync) { return _lastAnalysis; } }
    }

    public GameStateContribution Collect() => _current;

    /// <summary>Captures the game's client area and analyses it now; returns the new contribution.</summary>
    public GameStateContribution Refresh()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var previous = _current;
            var next = Evaluate();
            _current = next;
            if (previous.IsAvailable != next.IsAvailable) // Reasons change often (focus); only availability is logged.
            {
                LogStatusChanged(next.IsAvailable ? "available" : "unavailable", next.Detail ?? string.Empty);
            }

            return next;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            if (_analyzer.IsValueCreated)
            {
                _analyzer.Value.Dispose();
            }
        }
    }

    private string Initial() => !_settings.Enabled ? DisabledText : !_settings.IsConfigured ? NotConfiguredText : "Not analysed yet.";

    private const string DisabledText = "Screen analysis is disabled in configuration.";
    private const string NotConfiguredText = "No bars or indicators configured (ScreenAnalysis:Bars / Indicators).";

    private GameStateContribution Evaluate()
    {
        if (!_settings.Enabled)
        {
            return Unavailable(DisabledText);
        }

        if (!_settings.IsConfigured)
        {
            return Unavailable(NotConfiguredText);
        }

        var window = _windowTracker.Current.Window;
        if (_windowTracker.Current.Status != GameWindowStatus.Available || window is null)
        {
            return Unavailable("No game window.");
        }

        if (window.State == GameWindowState.Minimized)
        {
            return Unavailable("The game window is minimized.");
        }

        if (_settings.RequireForegroundWindow && !window.IsForeground)
        {
            return Unavailable("The game window is not in the foreground (screen capture would see other windows).");
        }

        try
        {
            var started = Stopwatch.GetTimestamp();
            using var frame = _capture.Capture(window.ClientBounds);
            if (frame is null || frame.Empty())
            {
                return Unavailable("Screen capture returned no image.");
            }

            var reading = _analyzer.Value.Analyze(frame);
            _lastAnalysis = Stopwatch.GetElapsedTime(started);
            return ToContribution(reading);
        }
        catch (Exception ex) when (ex is OpenCVException or OpenCvSharpException or ExternalException or InvalidOperationException)
        {
            return Unavailable($"Screen analysis failed: {ex.Message}");
        }
    }

    /// <summary>Turns a reading into game-state data (percentages on a 0–100 scale).</summary>
    internal GameStateContribution ToContribution(ScreenReading reading)
    {
        int? Percent(string field) => reading.Bars.TryGetValue(field, out var ratio) ? (int)Math.Round(ratio * PercentScale) : null;

        var hp = Percent(GameStateFieldNames.PlayerHp);
        var mp = Percent(GameStateFieldNames.PlayerMp);
        var dead = reading.Indicators.TryGetValue(IndicatorNames.PlayerDead, out var isDead) && isDead;
        if (dead)
        {
            hp = 0;
        }

        var issues = reading.Problems.Select(p => new StateValidationIssue(ValidationSeverity.Warning, "ScreenAnalysis", p)).ToList();
        if (hp is null && mp is null && reading.Indicators.Count == 0)
        {
            return GameStateContribution.Unavailable(Name, Kind, "Nothing could be read from the screen.", issues);
        }

        var player = new PlayerState
        {
            Hp = hp,
            MaxHp = hp is null ? null : PercentScale,
            Mp = mp,
            MaxMp = mp is null ? null : PercentScale,
        };
        var parts = new List<string>();
        if (hp is { } h)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"HP {h} %"));
        }

        if (mp is { } m)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"MP {m} %"));
        }

        if (dead)
        {
            parts.Add("dead");
        }

        return new GameStateContribution(Name, Kind, true, null, player, null, issues, parts.Count == 0 ? "No bar values." : string.Join(", ", parts));
    }

    private GameStateContribution Unavailable(string reason) => GameStateContribution.Unavailable(Name, Kind, reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Screen analysis {Status}: {Detail}")]
    private partial void LogStatusChanged(string status, string detail);
}
