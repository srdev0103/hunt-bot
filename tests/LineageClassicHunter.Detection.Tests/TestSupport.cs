using System.IO;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Detection.Capture;
using OpenCvSharp;

namespace LineageClassicHunter.Detection.Tests;

/// <summary>
/// Deterministic synthetic test data: a noisy "game scene" with monster sprites pasted at known positions.
/// Sprites are drawn procedurally so no binary assets are needed.
/// </summary>
internal static class SyntheticScene
{
    public const int Width = 640;
    public const int Height = 480;

    /// <summary>"Orc": a green disc with a dark cross (28 x 28).</summary>
    public static Mat OrcSprite()
    {
        var sprite = new Mat(28, 28, MatType.CV_8UC3, new Scalar(40, 40, 40));
        Cv2.Circle(sprite, new Point(14, 14), 11, new Scalar(40, 200, 60), -1);
        Cv2.Line(sprite, new Point(6, 14), new Point(22, 14), new Scalar(10, 10, 10), 3);
        Cv2.Line(sprite, new Point(14, 6), new Point(14, 22), new Scalar(10, 10, 10), 3);
        return sprite;
    }

    /// <summary>"Skeleton": a white triangle over a dark bar (24 x 32).</summary>
    public static Mat SkeletonSprite()
    {
        var sprite = new Mat(32, 24, MatType.CV_8UC3, new Scalar(30, 30, 30));
        Cv2.FillPoly(sprite, new[] { new[] { new Point(12, 2), new Point(22, 22), new Point(2, 22) } }, new Scalar(235, 235, 235));
        Cv2.Rectangle(sprite, new Rect(4, 25, 16, 5), new Scalar(90, 60, 200), -1);
        return sprite;
    }

    /// <summary>Uniform random noise background from a fixed seed.</summary>
    public static Mat Background(int seed = 7)
    {
        var scene = new Mat(Height, Width, MatType.CV_8UC3);
        var random = new Random(seed);
        var bytes = new byte[Width * Height * 3];
        random.NextBytes(bytes);
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)(60 + (bytes[i] % 60)); // Mid-grey noise: distinct from the sprites' structure.
        }

        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, scene.Data, bytes.Length);
        return scene;
    }

    public static void Paste(Mat scene, Mat sprite, int x, int y)
    {
        using var target = new Mat(scene, new Rect(x, y, sprite.Width, sprite.Height));
        sprite.CopyTo(target);
    }

    /// <summary>Writes sprites as PNG templates into a fresh temp directory.</summary>
    public static string WriteTemplates(params (string Name, Mat Sprite)[] sprites)
    {
        var directory = Path.Combine(Path.GetTempPath(), "LineageClassicHunter.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        foreach (var (name, sprite) in sprites)
        {
            Assert.True(Cv2.ImWrite(Path.Combine(directory, name + ".png"), sprite));
        }

        return directory;
    }
}

internal sealed class FakeCapture : IScreenCapture
{
    public Mat? Frame { get; set; }

    public ScreenRectangle? LastArea { get; private set; }

    public int Calls { get; private set; }

    public Mat? Capture(ScreenRectangle area)
    {
        Calls++;
        LastArea = area;
        return Frame?.Clone();
    }
}

internal sealed class FakeWindowTracker : IWindowTracker
{
    public GameWindowSnapshot Current { get; set; } = new(GameWindowStatus.NoProcess, null, null);

    public event EventHandler<GameWindowChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public void SetWindow(bool foreground = true, GameWindowState state = GameWindowState.Normal) =>
        Current = new GameWindowSnapshot(
            GameWindowStatus.Available,
            new GameWindowInfo(0x10, 1, "Game", "Cls", new ScreenRectangle(92, 69, 656, 519), new ScreenRectangle(100, 100, SyntheticScene.Width, SyntheticScene.Height), 96, state, true, foreground, true),
            null);

    public GameWindowSnapshot Refresh() => Current;
}

internal sealed class FakeGameStateProvider : IGameStateProvider
{
    public GameState Current { get; set; } = GameState.Initial;

    public event EventHandler<GameStateChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public void SetPlayer(WorldPosition position) =>
        Current = GameState.Initial with { Sequence = 1, Player = new PlayerState { Position = position } };

    public GameState Refresh() => Current;
}

internal sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
