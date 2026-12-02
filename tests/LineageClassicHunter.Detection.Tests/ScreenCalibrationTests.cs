using System.IO;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Detection.Calibration;
using LineageClassicHunter.Detection.Configuration;
using LineageClassicHunter.Detection.ScreenAnalysis;
using OpenCvSharp;

namespace LineageClassicHunter.Detection.Tests;

/// <summary>The calibration support: capturing the game window, saving templates and estimating bar colours.</summary>
public sealed class ScreenCalibrationTests
{
    private static readonly Scalar Dark = new(30, 30, 30);
    private static readonly ScreenRectangle BarRegion = new(10, 10, 200, 12);

    private readonly FakeWindowTracker _windows = new();
    private readonly FakeCapture _capture = new();

    private ScreenCalibration Create() => new(_windows, _capture);

    /// <summary>A frame with a full bar of <paramref name="colour"/> and "81/81" written over it in white.</summary>
    private static Mat FullBar(Scalar colour)
    {
        var frame = new Mat(SyntheticScene.Height, SyntheticScene.Width, MatType.CV_8UC3, Dark);
        Cv2.Rectangle(frame, new Rect(BarRegion.X, BarRegion.Y, BarRegion.Width, BarRegion.Height), colour, -1);
        Cv2.Rectangle(frame, new Rect(90, 12, 30, 8), new Scalar(255, 255, 255), -1);
        return frame;
    }

    private CapturedFrame Capture(Mat frame)
    {
        _windows.SetWindow();
        _capture.Frame = frame;
        var result = Create().CaptureGameWindow();
        Assert.Null(result.Error);
        return result.Frame!;
    }

    [Fact]
    public void Capture_ReadsTheGameWindowsClientArea_AsBgrPixels()
    {
        using var scene = FullBar(new Scalar(10, 20, 230));

        var frame = Capture(scene);

        Assert.Equal((SyntheticScene.Width, SyntheticScene.Height), (frame.Width, frame.Height));
        Assert.Equal(new ScreenRectangle(100, 100, SyntheticScene.Width, SyntheticScene.Height), _capture.LastArea);
        var at = ((BarRegion.Y + 1) * frame.Width + BarRegion.X + 1) * 3;
        Assert.Equal(new byte[] { 10, 20, 230 }, frame.Bgr[at..(at + 3)]);
    }

    [Fact]
    public void Capture_WithoutAUsableWindow_ExplainsWhy()
    {
        Assert.NotNull(Create().CaptureGameWindow().Error);

        _windows.SetWindow(state: GameWindowState.Minimized);
        Assert.Contains("minimized", Create().CaptureGameWindow().Error, StringComparison.OrdinalIgnoreCase);

        _windows.SetWindow();
        _capture.Frame = null;
        Assert.Equal("The screen could not be captured.", Create().CaptureGameWindow().Error);
    }

    [Fact]
    public void RedBar_GetsAHueRangeThatWrapsAroundRed_AndTheScreenAnalysisReadsItCorrectly()
    {
        // Red at hue 0, with slightly orange and slightly purple pixels on either side of the wrap.
        using var scene = FullBar(new Scalar(30, 30, 210));
        Cv2.Rectangle(scene, new Rect(10, 10, 40, 4), new Scalar(20, 50, 220), -1); // Hue ≈ 4.
        Cv2.Rectangle(scene, new Rect(60, 18, 40, 4), new Scalar(60, 20, 200), -1); // Hue ≈ 175.
        var frame = Capture(scene);

        var range = Create().EstimateBarColour(frame, BarRegion);

        Assert.NotNull(range);
        Assert.True(range.HueMin > range.HueMax, $"Expected a wrapped range, got {range.HueMin}..{range.HueMax}.");
        Assert.True(range.Coverage > 0.85, $"Coverage {range.Coverage}.");

        // The estimate, used as the bar's configuration, reads a 40 % bar as 40 %.
        var bar = new BarSettings
        {
            Field = GameStateFieldNames.PlayerHp,
            Region = new RegionSettings { X = BarRegion.X, Y = BarRegion.Y, Width = BarRegion.Width, Height = BarRegion.Height },
            HueMin = range.HueMin,
            HueMax = range.HueMax,
            SaturationMin = range.SaturationMin,
            SaturationMax = range.SaturationMax,
            ValueMin = range.ValueMin,
            ValueMax = range.ValueMax,
        };
        using var analyzer = new ScreenAnalyzer(new ScreenAnalysisSettings { Bars = [bar] }, AppContext.BaseDirectory);
        using var partly = FullBar(new Scalar(30, 30, 210));
        Cv2.Rectangle(partly, new Rect(10 + 80, 10, 120, 12), Dark, -1); // 80 of 200 pixels left.

        Assert.Equal(0.4, analyzer.Analyze(partly).Bars[GameStateFieldNames.PlayerHp], 2);
    }

    [Fact]
    public void BlueBar_GetsANonWrappingRangeAroundBlue()
    {
        var frame = Capture(FullBar(new Scalar(220, 60, 30)));

        var range = Create().EstimateBarColour(frame, BarRegion)!;

        Assert.True(range.HueMin <= range.HueMax);
        Assert.InRange(range.HueMin, 100, 120);
        Assert.InRange(range.HueMax, 110, 130);
    }

    [Fact]
    public void ARegionWithoutColour_IsNotABar()
    {
        var frame = Capture(FullBar(new Scalar(128, 128, 128))); // Grey: no saturation.

        Assert.Null(Create().EstimateBarColour(frame, BarRegion));
    }

    [Fact]
    public void RegionsOutsideTheFrame_AreRejected()
    {
        var frame = Capture(FullBar(new Scalar(30, 30, 210)));

        Assert.Throws<ArgumentException>(() => Create().EstimateBarColour(frame, new ScreenRectangle(-1, 0, 10, 10)));
        Assert.Throws<ArgumentException>(() => Create().SaveRegion(frame, new ScreenRectangle(0, 0, frame.Width + 1, 10), "x.png"));
        Assert.Throws<ArgumentException>(() => Create().EstimateBarColour(frame, new ScreenRectangle(5, 5, 0, 10)));
    }

    [Fact]
    public void SaveRegion_WritesTheCrop_WhichTheDetectorCanUseAsATemplate()
    {
        using var scene = SyntheticScene.Background();
        using var orc = SyntheticScene.OrcSprite();
        SyntheticScene.Paste(scene, orc, 120, 80);
        var frame = Capture(scene);
        var folder = Path.Combine(Path.GetTempPath(), "LineageClassicHunter.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "templates", "Orc.png");
        try
        {
            Create().SaveRegion(frame, new ScreenRectangle(120, 80, orc.Width, orc.Height), path);

            using var saved = Cv2.ImRead(path);
            Assert.Equal((orc.Width, orc.Height), (saved.Width, saved.Height));
            using var difference = new Mat();
            Cv2.Absdiff(saved, orc, difference);
            Assert.Equal(0, Cv2.CountNonZero(difference.Reshape(1)));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public void HueRange_GrowsAroundThePeak_AndWrapsAroundRed()
    {
        var histogram = new int[180];
        histogram[178] = 40;
        histogram[179] = 60;
        histogram[0] = 100;
        histogram[1] = 50;
        histogram[90] = 5; // A few stray pixels elsewhere are left out.

        var (min, max) = ScreenCalibration.HueRange(histogram, 255);

        Assert.Equal((178 - ScreenCalibration.HueMargin, 1 + ScreenCalibration.HueMargin), (min, max));
    }
}
