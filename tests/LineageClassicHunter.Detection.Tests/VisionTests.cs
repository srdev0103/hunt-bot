using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Detection.Configuration;
using LineageClassicHunter.Detection.Vision;
using OpenCvSharp;

namespace LineageClassicHunter.Detection.Tests;

public sealed class TemplateMatcherTests
{
    private static LoadedTemplate Template(string label, Mat sprite, double threshold = 0.85) => new(label, sprite, threshold);

    [Fact]
    public void FindsEveryInstance_AtTheExactPosition()
    {
        using var scene = SyntheticScene.Background();
        using var orc = SyntheticScene.OrcSprite();
        SyntheticScene.Paste(scene, orc, 50, 60);
        SyntheticScene.Paste(scene, orc, 300, 200);
        SyntheticScene.Paste(scene, orc, 500, 400);
        using var template = Template("Orc", orc.Clone());

        var matches = TemplateMatcher.Match(scene, [template], maxPerTemplate: 10, overlapThreshold: 0.3);

        Assert.Equal(
            [new ScreenRectangle(50, 60, 28, 28), new ScreenRectangle(300, 200, 28, 28), new ScreenRectangle(500, 400, 28, 28)],
            matches.Select(m => m.Bounds));
        Assert.All(matches, m => Assert.True(m.Confidence > 0.99));
    }

    [Fact]
    public void DistinguishesMonsterTypes()
    {
        using var scene = SyntheticScene.Background();
        using var orc = SyntheticScene.OrcSprite();
        using var skeleton = SyntheticScene.SkeletonSprite();
        SyntheticScene.Paste(scene, orc, 100, 100);
        SyntheticScene.Paste(scene, skeleton, 400, 300);
        using var orcTemplate = Template("Orc", orc.Clone());
        using var skeletonTemplate = Template("Skeleton", skeleton.Clone());

        var matches = TemplateMatcher.Match(scene, [orcTemplate, skeletonTemplate], 10, 0.3);

        Assert.Equal(2, matches.Count);
        Assert.Equal("Orc", matches.Single(m => m.Bounds.X == 100).Label);
        Assert.Equal("Skeleton", matches.Single(m => m.Bounds.X == 400).Label);
    }

    [Fact]
    public void BackgroundAlone_ProducesNoMatches()
    {
        using var scene = SyntheticScene.Background();
        using var template = Template("Orc", SyntheticScene.OrcSprite());

        Assert.Empty(TemplateMatcher.Match(scene, [template], 10, 0.3));
    }

    [Fact]
    public void Grayscale_MatchingWorksToo()
    {
        using var scene = SyntheticScene.Background();
        using var orc = SyntheticScene.OrcSprite();
        SyntheticScene.Paste(scene, orc, 210, 150);
        using var grayScene = new Mat();
        Cv2.CvtColor(scene, grayScene, ColorConversionCodes.BGR2GRAY);
        var grayOrc = new Mat();
        Cv2.CvtColor(orc, grayOrc, ColorConversionCodes.BGR2GRAY);
        using var template = Template("Orc", grayOrc);

        Assert.Equal(new ScreenRectangle(210, 150, 28, 28), Assert.Single(TemplateMatcher.Match(grayScene, [template], 10, 0.3)).Bounds);
    }

    [Fact]
    public void MaxPerTemplate_CapsResults()
    {
        using var scene = SyntheticScene.Background();
        using var orc = SyntheticScene.OrcSprite();
        for (var i = 0; i < 5; i++)
        {
            SyntheticScene.Paste(scene, orc, 20 + (i * 100), 50);
        }

        using var template = Template("Orc", orc.Clone());

        Assert.Equal(2, TemplateMatcher.Match(scene, [template], maxPerTemplate: 2, overlapThreshold: 0.3).Count);
    }

    [Fact]
    public void TemplateLargerThanFrame_IsSkipped()
    {
        using var small = new Mat(10, 10, MatType.CV_8UC3, Scalar.All(0));
        using var template = Template("Orc", SyntheticScene.OrcSprite());

        Assert.Empty(TemplateMatcher.Match(small, [template], 10, 0.3));
    }

    [Fact]
    public void SuppressOverlaps_KeepsTheBestOfOverlappingBoxes()
    {
        var matches = new[]
        {
            new TemplateMatch("A", new ScreenRectangle(0, 0, 20, 20), 0.90),
            new TemplateMatch("B", new ScreenRectangle(2, 2, 20, 20), 0.95),
            new TemplateMatch("C", new ScreenRectangle(100, 100, 20, 20), 0.80),
        };

        var kept = TemplateMatcher.SuppressOverlaps(matches, 0.3);

        Assert.Equal(["B", "C"], kept.Select(m => m.Label));
    }

    [Theory]
    [InlineData(0, 0, 10, 10, 0, 0, 10, 10, 1.0)]
    [InlineData(0, 0, 10, 10, 20, 20, 10, 10, 0.0)]
    [InlineData(0, 0, 10, 10, 5, 0, 10, 10, 50.0 / 150.0)]
    public void IntersectionOverUnion(int ax, int ay, int aw, int ah, int bx, int by, int bw, int bh, double expected)
    {
        Assert.Equal(expected, TemplateMatcher.IntersectionOverUnion(new ScreenRectangle(ax, ay, aw, ah), new ScreenRectangle(bx, by, bw, bh)), 6);
    }
}

public sealed class ScreenToWorldProjectionTests
{
    private static readonly ScreenRectangle Client = new(0, 0, 640, 480); // Player stands at (320, 240).

    private static ScreenRectangle BoxWithFeetAt(double x, double y) =>
        new((int)(x - 10), (int)(y - 18), 20, 20); // FootRatio 0.9 → feet at top + 18.

    [Theory]
    [InlineData(320 + 32, 240 + 16, 1, 0)]  // half a tile right and down = +1 world X
    [InlineData(320 - 32, 240 + 16, 0, 1)]  // half a tile left and down = +1 world Y
    [InlineData(320 + 64, 240, 1, -1)]      // one tile right = +1 X, -1 Y
    [InlineData(320, 240, 0, 0)]
    public void Isometric(double footX, double footY, double expectedDx, double expectedDy)
    {
        var position = ScreenToWorldProjection.Project(BoxWithFeetAt(footX, footY), Client, new WorldPosition(100, 200, 4), new ProjectionSettings());

        Assert.Equal(new WorldPosition(100 + expectedDx, 200 + expectedDy, 4), position);
    }

    [Fact]
    public void Linear_AndCustomAnchor()
    {
        var settings = new ProjectionSettings { Mode = ProjectionMode.Linear, TileWidth = 10, TileHeight = 20, PlayerScreenX = 100, PlayerScreenY = 100 };

        var position = ScreenToWorldProjection.Project(BoxWithFeetAt(150, 140), Client, new WorldPosition(0, 0), settings);

        Assert.Equal(new WorldPosition(5, 2), position);
    }

    [Fact]
    public void UnknownPlayerPosition_GivesNoEstimate()
    {
        Assert.Null(ScreenToWorldProjection.Project(BoxWithFeetAt(1, 1), Client, null, new ProjectionSettings()));
    }
}
