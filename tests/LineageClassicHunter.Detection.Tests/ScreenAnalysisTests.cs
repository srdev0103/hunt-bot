using System.IO;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Detection.Configuration;
using LineageClassicHunter.Detection.DependencyInjection;
using LineageClassicHunter.Detection.ScreenAnalysis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace LineageClassicHunter.Detection.Tests;

/// <summary>Screen analysis (correction C7): HP/MP bars and the death indicator read from synthetic frames.</summary>
public sealed class ScreenAnalyzerTests
{
    private static readonly Scalar Red = new(0, 0, 230);     // BGR: hue 0.
    private static readonly Scalar Blue = new(230, 0, 0);    // BGR: hue 120.
    private static readonly Scalar Dark = new(30, 30, 30);   // Unsaturated: never bar colour.

    private static BarSettings RedBar(BarDirection direction = BarDirection.LeftToRight, int x = 10, int y = 10, int width = 200, int height = 12) => new()
    {
        Field = GameStateFieldNames.PlayerHp,
        Region = new RegionSettings { X = x, Y = y, Width = width, Height = height },
        Direction = direction,
        HueMin = 170,
        HueMax = 10, // Wraps around red.
        SaturationMin = 120,
        ValueMin = 120,
    };

    /// <summary>A frame with a bar region whose <paramref name="ratio"/> is filled (in the fill direction), the rest dark.</summary>
    private static Mat Frame(BarSettings bar, double ratio, Scalar? colour = null)
    {
        var frame = new Mat(SyntheticScene.Height, SyntheticScene.Width, MatType.CV_8UC3, Dark);
        var r = bar.Region;
        var horizontal = bar.Direction is BarDirection.LeftToRight or BarDirection.RightToLeft;
        var filled = (int)Math.Round((horizontal ? r.Width : r.Height) * ratio);
        var fill = bar.Direction switch
        {
            BarDirection.LeftToRight => new Rect(r.X, r.Y, filled, r.Height),
            BarDirection.RightToLeft => new Rect(r.X + r.Width - filled, r.Y, filled, r.Height),
            BarDirection.TopToBottom => new Rect(r.X, r.Y, r.Width, filled),
            _ => new Rect(r.X, r.Y + r.Height - filled, r.Width, filled),
        };
        if (filled > 0)
        {
            Cv2.Rectangle(frame, fill, colour ?? Red, -1);
        }

        return frame;
    }

    private static ScreenAnalyzer Analyzer(params BarSettings[] bars) =>
        new(new ScreenAnalysisSettings { Bars = [.. bars] }, AppContext.BaseDirectory);

    [Theory]
    [InlineData(BarDirection.LeftToRight, 0.0)]
    [InlineData(BarDirection.LeftToRight, 0.37)]
    [InlineData(BarDirection.LeftToRight, 1.0)]
    [InlineData(BarDirection.RightToLeft, 0.37)]
    [InlineData(BarDirection.TopToBottom, 0.6)]
    [InlineData(BarDirection.BottomToTop, 0.25)]
    public void Bars_AreReadAsAFillRatio_InEveryDirection(BarDirection direction, double ratio)
    {
        var bar = direction is BarDirection.LeftToRight or BarDirection.RightToLeft
            ? RedBar(direction)
            : RedBar(direction, width: 12, height: 200);
        using var analyzer = Analyzer(bar);
        using var frame = Frame(bar, ratio);

        var reading = analyzer.Analyze(frame);

        Assert.Equal(ratio, reading.Bars[GameStateFieldNames.PlayerHp], 2);
        Assert.Empty(reading.Problems);
    }

    [Fact]
    public void OtherColours_DoNotCountAsFill()
    {
        var bar = RedBar();
        using var analyzer = Analyzer(bar);
        using var frame = Frame(bar, 0.8, Blue);

        Assert.Equal(0, analyzer.Analyze(frame).Bars[GameStateFieldNames.PlayerHp]);
    }

    [Fact]
    public void TextOrAGapInsideTheFill_DoesNotShortenTheReading()
    {
        var bar = RedBar();
        using var analyzer = Analyzer(bar);
        using var frame = Frame(bar, 0.7);
        Cv2.Rectangle(frame, new Rect(60, 10, 30, 12), Dark, -1); // "73/100" written over the bar.

        Assert.Equal(0.7, analyzer.Analyze(frame).Bars[GameStateFieldNames.PlayerHp], 2);
    }

    [Fact]
    public void ALineNeedsTheConfiguredCoverage()
    {
        var bar = RedBar();
        bar.MinLineCoverage = 0.9;
        using var analyzer = Analyzer(bar);
        using var frame = Frame(bar, 1.0);
        Cv2.Rectangle(frame, new Rect(10, 10, 200, 3), Dark, -1); // A quarter of every column covered: below 90 %.

        Assert.Equal(0, analyzer.Analyze(frame).Bars[GameStateFieldNames.PlayerHp]);
    }

    [Fact]
    public void ARegionOutsideTheFrame_IsAProblem_NotAReading()
    {
        var bar = RedBar(x: SyntheticScene.Width - 50);
        using var analyzer = Analyzer(bar);
        using var frame = Frame(RedBar(), 0.5);

        var reading = analyzer.Analyze(frame);

        Assert.Empty(reading.Bars);
        Assert.Contains("outside", Assert.Single(reading.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void TheDeathIndicator_IsFoundByTemplateMatching()
    {
        using var marker = new Mat(24, 40, MatType.CV_8UC3, Dark);
        Cv2.PutText(marker, "RIP", new Point(2, 18), HersheyFonts.HersheySimplex, 0.6, Scalar.White, 2);
        var folder = SyntheticScene.WriteTemplates(("dead", marker));
        var path = Path.Combine(folder, "dead.png");
        var settings = new ScreenAnalysisSettings
        {
            Indicators = [new IndicatorSettings { Name = IndicatorNames.PlayerDead, Template = path, Region = new RegionSettings { X = 100, Y = 100, Width = 200, Height = 100 } }],
        };
        using var analyzer = new ScreenAnalyzer(settings, folder);
        using var alive = new Mat(SyntheticScene.Height, SyntheticScene.Width, MatType.CV_8UC3, new Scalar(90, 120, 60));
        using var dead = alive.Clone();
        using (var target = new Mat(dead, new Rect(150, 130, 40, 24)))
        {
            marker.CopyTo(target);
        }

        Assert.False(analyzer.Analyze(alive).Indicators[IndicatorNames.PlayerDead]);
        Assert.True(analyzer.Analyze(dead).Indicators[IndicatorNames.PlayerDead]);
    }

    [Fact]
    public void AMissingIndicatorTemplate_IsReportedAsAProblem()
    {
        var settings = new ScreenAnalysisSettings { Indicators = [new IndicatorSettings { Name = IndicatorNames.PlayerDead, Template = "missing.png" }] };
        using var analyzer = new ScreenAnalyzer(settings, AppContext.BaseDirectory);
        using var frame = new Mat(SyntheticScene.Height, SyntheticScene.Width, MatType.CV_8UC3, Dark);

        Assert.Contains("template not found", Assert.Single(analyzer.Analyze(frame).Problems), StringComparison.Ordinal);
    }
}

public sealed class ScreenAnalysisDataProviderTests
{
    private readonly FakeWindowTracker _window = new();
    private readonly FakeCapture _capture = new();

    private ScreenAnalysisDataProvider Create(ScreenAnalysisSettings settings) =>
        new(_window, _capture, Options.Create(settings), NullLogger<ScreenAnalysisDataProvider>.Instance, AppContext.BaseDirectory);

    private static ScreenAnalysisSettings HpAndMp() => new()
    {
        Bars =
        [
            new BarSettings { Field = GameStateFieldNames.PlayerHp, Region = new RegionSettings { X = 10, Y = 10, Width = 100, Height = 10 }, HueMin = 170, HueMax = 10 },
            new BarSettings { Field = GameStateFieldNames.PlayerMp, Region = new RegionSettings { X = 10, Y = 30, Width = 100, Height = 10 }, HueMin = 110, HueMax = 130 },
        ],
    };

    [Fact]
    public void BarsBecomePercentages_OnAScaleOf100_WithNoClientOrMonsterData()
    {
        _window.SetWindow();
        var frame = new Mat(SyntheticScene.Height, SyntheticScene.Width, MatType.CV_8UC3, new Scalar(30, 30, 30));
        Cv2.Rectangle(frame, new Rect(10, 10, 73, 10), new Scalar(0, 0, 230), -1);
        Cv2.Rectangle(frame, new Rect(10, 30, 40, 10), new Scalar(230, 0, 0), -1);
        _capture.Frame = frame;
        using var provider = Create(HpAndMp());

        var contribution = provider.Refresh();

        Assert.True(contribution.IsAvailable);
        Assert.Equal((GameDataSourceKind.ScreenAnalysis, 50), (provider.Kind, provider.Priority));
        Assert.Equal((73, 100, 40, 100), (contribution.Player!.Hp, contribution.Player.MaxHp, contribution.Player.Mp, contribution.Player.MaxMp));
        Assert.Equal(0.73, contribution.Player.HpRatio);
        Assert.Null(contribution.Client);
        Assert.Null(contribution.Monsters);
        Assert.Equal("HP 73 %, MP 40 %", contribution.Detail);
        Assert.Same(contribution, provider.Collect()); // Collect returns the latest analysis without capturing.
        Assert.Equal(1, _capture.Calls);
    }

    [Fact]
    public void TheDeathIndicator_SuppliesHpZero()
    {
        using var provider = Create(HpAndMp());
        var reading = new ScreenReading(
            new Dictionary<string, double> { [GameStateFieldNames.PlayerHp] = 0.4 },
            new Dictionary<string, bool> { [IndicatorNames.PlayerDead] = true },
            []);

        var contribution = provider.ToContribution(reading);

        Assert.Equal((0, 100), (contribution.Player!.Hp, contribution.Player.MaxHp));
        Assert.False(contribution.Player.IsAlive);
        Assert.Equal("HP 0 %, dead", contribution.Detail);
    }

    [Fact]
    public void Problems_BecomeWarnings_AndNothingReadable_IsUnavailable()
    {
        using var provider = Create(HpAndMp());

        var contribution = provider.ToContribution(new ScreenReading(new Dictionary<string, double>(), new Dictionary<string, bool>(), ["Bar 'Player.Hp': region outside."]));

        Assert.False(contribution.IsAvailable);
        Assert.Equal(ValidationSeverity.Warning, Assert.Single(contribution.Issues).Severity);
    }

    [Theory]
    [InlineData("disabled", "disabled in configuration")]
    [InlineData("unconfigured", "No bars or indicators configured")]
    [InlineData("no-window", "No game window")]
    [InlineData("minimized", "minimized")]
    [InlineData("background", "not in the foreground")]
    [InlineData("capture-failed", "returned no image")]
    public void WithoutAUsableFrame_ItIsUnavailable_AndSaysWhy(string situation, string reason)
    {
        var settings = situation switch
        {
            "disabled" => new ScreenAnalysisSettings { Enabled = false, Bars = HpAndMp().Bars },
            "unconfigured" => new ScreenAnalysisSettings(),
            _ => HpAndMp(),
        };
        switch (situation)
        {
            case "minimized": _window.SetWindow(state: GameWindowState.Minimized); break;
            case "background": _window.SetWindow(foreground: false); break;
            case "capture-failed": _window.SetWindow(); break;
        }

        using var provider = Create(settings);

        var contribution = provider.Refresh();

        Assert.False(contribution.IsAvailable);
        Assert.Contains(reason, contribution.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ScreenAnalysis:Bars:0:Field", "Player.Level")]
    [InlineData("ScreenAnalysis:Bars:0:Region:Width", "0")]
    [InlineData("ScreenAnalysis:Bars:0:SaturationMin", "300")]
    [InlineData("ScreenAnalysis:Bars:0:MinLineCoverage", "0")]
    [InlineData("ScreenAnalysis:Indicators:0:Name", "Player.Happy")]
    [InlineData("ScreenAnalysis:PollingIntervalMilliseconds", "10")]
    public void InvalidSettings_FailOnResolve(string key, string value)
    {
        var values = new Dictionary<string, string?>
        {
            ["ScreenAnalysis:Bars:0:Field"] = "Player.Hp",
            ["ScreenAnalysis:Bars:0:Region:Width"] = "100",
            ["ScreenAnalysis:Bars:0:Region:Height"] = "10",
            ["ScreenAnalysis:Indicators:0:Name"] = "Player.Dead",
            ["ScreenAnalysis:Indicators:0:Template"] = "dead.png",
            [key] = value,
        };
        using var provider = Registration(values);

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<ScreenAnalysisSettings>>().Value);
    }

    [Fact]
    public void AddDetection_RegistersTheScreenAnalysisProvider_ForTheGameStateProvider()
    {
        using var provider = Registration(new Dictionary<string, string?>());

        var screen = provider.GetRequiredService<IScreenAnalysisDataProvider>();
        Assert.Contains(screen, provider.GetServices<IGameStateDataProvider>());
        Assert.Contains(provider.GetServices<IApplicationModule>(), m => m is { Name: "Screen Analysis", Order: 350 });
        Assert.NotNull(provider.GetRequiredService<IOptions<ScreenAnalysisSettings>>().Value); // Shipped default: valid, not configured.
    }

    private static ServiceProvider Registration(Dictionary<string, string?> values)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IWindowTracker>(new FakeWindowTracker());
        services.AddSingleton<IGameStateProvider>(new FakeGameStateProvider());
        services.AddDetection(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
