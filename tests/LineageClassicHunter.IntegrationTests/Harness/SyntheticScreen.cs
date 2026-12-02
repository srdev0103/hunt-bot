using System.Globalization;
using System.IO;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Detection.Capture;
using OpenCvSharp;

namespace LineageClassicHunter.IntegrationTests.Harness;

/// <summary>
/// Presents the <see cref="ScriptedWorld"/> to the application as <b>screen pixels</b>: replaces only the screen capture,
/// rendering each living monster's sprite where the shared <see cref="ScreenProjection"/> puts it. The real Detection
/// Engine then finds the sprites by template matching and projects them back to world positions, and the real Tracking
/// fuses them, exactly as with the game's screen. Nothing is captured from the real screen.
/// </summary>
/// <remarks>
/// Each label gets its own sprite (a seeded random pattern, so template matching is unambiguous), written as a PNG
/// template file that the application loads through its normal <c>Detection:Templates</c> configuration.
/// Dead monsters are not drawn (corpses vanish), so visual tracks of killed monsters age out.
/// </remarks>
internal sealed class SyntheticScreen : IScreenCapture, IDisposable
{
    public const int SpriteWidth = 28;
    public const int SpriteHeight = 40;
    public const double TemplateThreshold = 0.9;

    private static readonly Scalar Background = new(70, 80, 60);

    private readonly ScriptedWorld _world;
    private readonly Dictionary<string, Mat> _sprites = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _templatePaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _sync = new();
    private int _captures;

    public SyntheticScreen(ScriptedWorld world, string folder, IEnumerable<string> labels)
    {
        _world = world;
        Directory.CreateDirectory(folder);
        var seed = 11;
        foreach (var label in labels.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var sprite = new Mat(SpriteHeight, SpriteWidth, MatType.CV_8UC3);
            var random = new Random(seed++); // Deterministic sprites.
            for (var y = 0; y < SpriteHeight; y++)
            {
                for (var x = 0; x < SpriteWidth; x++)
                {
                    sprite.Set(y, x, new Vec3b((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
                }
            }

            _sprites[label] = sprite;
            var path = Path.Combine(folder, $"template-{label}.png");
            Cv2.ImWrite(path, sprite);
            _templatePaths[label] = path;
        }
    }

    /// <summary>Number of frames produced so far.</summary>
    public int Captures
    {
        get { lock (_sync) { return _captures; } }
    }

    /// <summary>Monsters with these IDs are not drawn (e.g. hidden behind an obstacle).</summary>
    public HashSet<long> Hidden { get; } = [];

    /// <summary>When true, capture fails (returns no image), like a failing BitBlt.</summary>
    public bool FailCaptures { get; set; }

    /// <summary>Draws the player's HP bar (red, filled by the world's HP) at <see cref="HpBar"/>.</summary>
    public bool DrawHpBar { get; init; }

    /// <summary>The HP bar's place in the client area.</summary>
    public static Rect HpBar { get; } = new(20, 20, 200, 12);

    /// <summary>Configuration that enables detection with this screen's templates (flat configuration keys).</summary>
    public IReadOnlyDictionary<string, string?> Settings()
    {
        var settings = new Dictionary<string, string?>
        {
            ["ScreenAnalysis:PollingIntervalMilliseconds"] = "50",
            ["Detection:Enabled"] = "true",
            ["Detection:PollingIntervalMilliseconds"] = "50",
            ["Detection:RequireForegroundWindow"] = "true",
        };
        if (DrawHpBar)
        {
            const string bar = "ScreenAnalysis:Bars:0";
            settings[$"{bar}:Field"] = "Player.Hp";
            settings[$"{bar}:Region:X"] = HpBar.X.ToString(CultureInfo.InvariantCulture);
            settings[$"{bar}:Region:Y"] = HpBar.Y.ToString(CultureInfo.InvariantCulture);
            settings[$"{bar}:Region:Width"] = HpBar.Width.ToString(CultureInfo.InvariantCulture);
            settings[$"{bar}:Region:Height"] = HpBar.Height.ToString(CultureInfo.InvariantCulture);
            settings[$"{bar}:HueMin"] = "170";
            settings[$"{bar}:HueMax"] = "10";
            settings[$"{bar}:SaturationMin"] = "120";
            settings[$"{bar}:ValueMin"] = "120";
        }

        var i = 0;
        foreach (var (label, path) in _templatePaths)
        {
            settings[$"Detection:Templates:{i}:Label"] = label;
            settings[$"Detection:Templates:{i}:Path"] = path;
            settings[$"Detection:Templates:{i}:Threshold"] = TemplateThreshold.ToString(CultureInfo.InvariantCulture);
            i++;
        }

        return settings;
    }

    public Mat? Capture(ScreenRectangle area)
    {
        if (FailCaptures)
        {
            return null;
        }

        var world = _world.Snapshot();
        var frame = new Mat(area.Height, area.Width, MatType.CV_8UC3, Background);
        var player = new WorldPosition(world.PlayerX, world.PlayerY, ScriptedWorld.MapId);
        var projection = _world.Projection;
        HashSet<long> hidden;
        lock (_sync)
        {
            _captures++;
            hidden = [.. Hidden];
        }

        if (DrawHpBar)
        {
            var filled = (int)Math.Round(HpBar.Width * Math.Clamp(world.Hp / (double)ScriptedWorld.MaxHp, 0, 1));
            Cv2.Rectangle(frame, HpBar, new Scalar(40, 40, 40), -1);
            if (filled > 0)
            {
                Cv2.Rectangle(frame, new Rect(HpBar.X, HpBar.Y, filled, HpBar.Height), new Scalar(0, 0, 230), -1);
            }
        }

        foreach (var monster in world.Monsters.Where(m => m.HpRatio > 0 && !hidden.Contains(m.Id)))
        {
            if (!_sprites.TryGetValue(monster.Name, out var sprite)
                || projection.WorldToClient(new WorldPosition(monster.X, monster.Y, ScriptedWorld.MapId), player, area.Width, area.Height) is not { } feet)
            {
                continue;
            }

            // Inverse of ScreenProjection.BoxToWorld: the feet are at (centre, FootRatio of the height).
            var left = (int)Math.Round(feet.X - (SpriteWidth / 2.0));
            var top = (int)Math.Round(feet.Y - (SpriteHeight * projection.FootRatio));
            if (left < 0 || top < 0 || left + SpriteWidth > area.Width || top + SpriteHeight > area.Height)
            {
                continue; // Off screen.
            }

            using var target = new Mat(frame, new Rect(left, top, SpriteWidth, SpriteHeight));
            sprite.CopyTo(target);
        }

        return frame;
    }

    public void Dispose()
    {
        foreach (var sprite in _sprites.Values)
        {
            sprite.Dispose();
        }
    }
}
