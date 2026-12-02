using System.IO;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Detection.Configuration;
using LineageClassicHunter.Detection.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace LineageClassicHunter.Detection.Tests;

public sealed class MonsterDetectorTests : IDisposable
{
    private readonly FakeWindowTracker _window = new();
    private readonly FakeGameStateProvider _gameState = new();
    private readonly FakeCapture _capture = new();
    private readonly ManualTimeProvider _time = new();
    private readonly string _templateDirectory;
    private readonly Mat _orc = SyntheticScene.OrcSprite();
    private readonly Mat _skeleton = SyntheticScene.SkeletonSprite();

    public MonsterDetectorTests()
    {
        _templateDirectory = SyntheticScene.WriteTemplates(("orc", _orc), ("skeleton", _skeleton));
        var scene = SyntheticScene.Background();
        SyntheticScene.Paste(scene, _orc, 306, 208);      // Feet at (320, 233.2): just above the player.
        SyntheticScene.Paste(scene, _skeleton, 340, 230);
        _capture.Frame = scene;
        _window.SetWindow();
        _gameState.SetPlayer(new WorldPosition(32_800, 32_800, 4));
    }

    public void Dispose()
    {
        _capture.Frame?.Dispose();
        _orc.Dispose();
        _skeleton.Dispose();
        try
        {
            Directory.Delete(_templateDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    private MonsterDetector Create(Action<DetectionSettings>? configure = null)
    {
        var settings = new DetectionSettings
        {
            Templates =
            [
                new DetectionTemplate { Label = "Orc", Path = "orc.png", Threshold = 0.9 },
                new DetectionTemplate { Label = "Skeleton", Path = "skeleton.png", Threshold = 0.9 },
            ],
        };
        configure?.Invoke(settings);
        return new MonsterDetector(_window, _gameState, _capture, Options.Create(settings), Options.Create(new ScreenProjection()), _time, NullLogger<MonsterDetector>.Instance, _templateDirectory);
    }

    [Fact]
    public void Detect_CapturesClientArea_FindsMonsters_AndEstimatesWorldPositions()
    {
        using var detector = Create();

        var snapshot = detector.Detect();

        Assert.Equal(DetectionStatus.Ok, snapshot.Status);
        Assert.Equal(1, snapshot.FrameNumber);
        Assert.Equal(_window.Current.Window!.ClientBounds, _capture.LastArea);
        Assert.Equal(["Orc", "Skeleton"], snapshot.Detections.Select(d => d.Label));
        var orc = snapshot.Detections[0];
        Assert.Equal(306, orc.Bounds.X);
        Assert.True(orc.Confidence > 0.99);
        Assert.Equal(4, orc.EstimatedPosition!.Value.MapId);
        Assert.True(orc.EstimatedPosition.Value.DistanceTo(new WorldPosition(32_800, 32_800, 4)) < 1.5);
        Assert.Null(snapshot.Detail);
    }

    [Fact]
    public void Detect_InColor_AlsoWorks()
    {
        using var detector = Create(s => s.Grayscale = false);

        Assert.Equal(2, detector.Detect().Detections.Count);
    }

    [Fact]
    public void Detect_WithoutPlayerPosition_ReportsDetectionsWithoutWorldPositions()
    {
        _gameState.Current = GameState.Initial;
        using var detector = Create();

        var snapshot = detector.Detect();

        Assert.All(snapshot.Detections, d => Assert.Null(d.EstimatedPosition));
        Assert.Contains("Player position unknown", snapshot.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Disabled_NeverCaptures()
    {
        using var detector = Create(s => s.Enabled = false);

        Assert.Equal(DetectionStatus.Disabled, detector.Detect().Status);
        Assert.Equal(0, _capture.Calls);
    }

    [Fact]
    public void NoTemplates_IsNotConfigured()
    {
        using var detector = Create(s => s.Templates = []);

        var snapshot = detector.Detect();

        Assert.Equal(DetectionStatus.NotConfigured, snapshot.Status);
        Assert.Contains("Detection:Templates", snapshot.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingTemplateFile_IsReported()
    {
        using var detector = Create(s => s.Templates = [new DetectionTemplate { Label = "Ghost", Path = "missing.png" }]);

        var snapshot = detector.Detect();

        Assert.Equal(DetectionStatus.NotConfigured, snapshot.Status);
        Assert.Contains("file not found", snapshot.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingFile_DoesNotDisableTheOtherTemplates()
    {
        using var detector = Create(s => s.Templates.Add(new DetectionTemplate { Label = "Ghost", Path = "missing.png" }));

        Assert.Equal(DetectionStatus.Ok, detector.Detect().Status);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("minimized")]
    [InlineData("background")]
    public void UnusableWindow_IsNoWindow_WithoutCapturing(string situation)
    {
        switch (situation)
        {
            case "none": _window.Current = new GameWindowSnapshot(GameWindowStatus.NoProcess, null, null); break;
            case "minimized": _window.SetWindow(state: GameWindowState.Minimized); break;
            case "background": _window.SetWindow(foreground: false); break;
        }

        using var detector = Create();

        Assert.Equal(DetectionStatus.NoWindow, detector.Detect().Status);
        Assert.Equal(0, _capture.Calls);
    }

    [Fact]
    public void BackgroundWindow_IsCapturedWhenForegroundIsNotRequired()
    {
        _window.SetWindow(foreground: false);
        using var detector = Create(s => s.RequireForegroundWindow = false);

        Assert.Equal(DetectionStatus.Ok, detector.Detect().Status);
    }

    [Fact]
    public void FailedCapture_IsCaptureFailed()
    {
        _capture.Frame = null;
        using var detector = Create();

        Assert.Equal(DetectionStatus.CaptureFailed, detector.Detect().Status);
    }

    [Fact]
    public void EveryFrame_IsPublished_WithIncreasingFrameNumbers()
    {
        using var detector = Create();
        var frames = new List<long>();
        detector.Changed += (_, e) => frames.Add(e.Current.FrameNumber);

        detector.Detect();
        _time.Advance(TimeSpan.FromMilliseconds(300));
        detector.Detect();

        Assert.Equal([1L, 2L], frames);
    }

    [Fact]
    public async Task Current_IsReadableWhileADetectionPassIsRunning()
    {
        var token = TestContext.Current.CancellationToken;
        var blocking = new BlockingCapture { Frame = _capture.Frame };
        var settings = Options.Create(new DetectionSettings { Templates = [new DetectionTemplate { Label = "Orc", Path = "orc.png" }] });
        using var detector = new MonsterDetector(_window, _gameState, blocking, settings, Options.Create(new ScreenProjection()), _time, NullLogger<MonsterDetector>.Instance, _templateDirectory);

        var pass = Task.Run(detector.Detect, token);
        await Task.Run(() => blocking.Entered.Wait(token), token).WaitAsync(TimeSpan.FromSeconds(10), token);

        // If Current took the detection lock, this read would hang until the capture is released.
        var snapshot = await Task.Run(() => detector.Current, token).WaitAsync(TimeSpan.FromSeconds(2), token);
        Assert.Equal(DetectionStatus.Unknown, snapshot.Status);

        blocking.Release.Set();
        await pass.WaitAsync(TimeSpan.FromSeconds(10), token);
        Assert.Equal(DetectionStatus.Ok, detector.Current.Status);
    }

    private sealed class BlockingCapture : Capture.IScreenCapture
    {
        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public Mat? Frame { get; set; }

        public Mat? Capture(Abstractions.Geometry.ScreenRectangle area)
        {
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(10));
            return Frame?.Clone();
        }
    }

    [Fact]
    public void AddDetection_RegistersDetectorAndModule()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IWindowTracker>(_window);
        services.AddSingleton<IGameStateProvider>(_gameState);
        services.AddDetection(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.IsType<MonsterDetector>(provider.GetRequiredService<IMonsterDetector>());
        // The Detection project hosts monster detection and (since C7) the screen analysis, each with its own module.
        Assert.Equal(
            [("Screen Analysis", 350), ("Detection", 500)],
            provider.GetServices<IApplicationModule>().OrderBy(m => m.Order).Select(m => (m.Name, m.Order)));
        Assert.Equal(DetectionStatus.NotConfigured, provider.GetRequiredService<IMonsterDetector>().Detect().Status);
    }

    [Theory]
    [InlineData("Detection:PollingIntervalMilliseconds", "1")]
    [InlineData("Detection:Templates:0:Label", "")]
    [InlineData("Detection:OverlapThreshold", "2")]
    public void InvalidSettings_FailOnResolve(string key, string value)
    {
        var values = new Dictionary<string, string?>
        {
            ["Detection:Templates:0:Label"] = "Orc",
            ["Detection:Templates:0:Path"] = "orc.png",
        };
        values[key] = value; // Overrides the valid default when the key is the same.
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection().AddLogging().AddDetection(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<DetectionSettings>>().Value);
    }

    [Theory]
    [InlineData("ScreenProjection:TileWidth", "0")]
    [InlineData("ScreenProjection:FootRatio", "2")]
    public void InvalidSharedProjection_FailsOnResolve(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        using var provider = new ServiceCollection().AddLogging().AddDetection(configuration).BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<ScreenProjection>>().Value);
    }
}
