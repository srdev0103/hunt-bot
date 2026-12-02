using LineageClassicHunter.Detection.Configuration;
using OpenCvSharp;

namespace LineageClassicHunter.Detection.ScreenAnalysis;

/// <summary>What one frame shows.</summary>
/// <param name="Bars">Fill ratio 0..1 per bar field (e.g. <c>Player.Hp</c>); a bar that could not be read is absent.</param>
/// <param name="Indicators">Detected state of each configured indicator.</param>
/// <param name="Problems">Configured items that could not be analysed, with the reason.</param>
internal sealed record ScreenReading(
    IReadOnlyDictionary<string, double> Bars,
    IReadOnlyDictionary<string, bool> Indicators,
    IReadOnlyList<string> Problems);

/// <summary>
/// Reads status bars and state indicators from a captured game frame (traditional computer vision, deterministic).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Bars</b>: the region is converted to HSV and thresholded to the bar colour (a hue range with
/// HueMin &gt; HueMax wraps around red). Along the fill direction, a line counts as filled when at least
/// <see cref="BarSettings.MinLineCoverage"/> of its pixels are bar colour; the fill ratio is the position of the last
/// filled line over the bar length. Text or a small gap inside the filled part therefore does not shorten the reading.</item>
/// <item><b>Indicators</b>: template matching (<c>TM_CCOEFF_NORMED</c>) in the region; present when the best score
/// reaches the threshold.</item>
/// </list>
/// </remarks>
internal sealed class ScreenAnalyzer : IDisposable
{
    private readonly ScreenAnalysisSettings _settings;
    private readonly List<(IndicatorSettings Settings, Mat Template)> _indicators = [];
    private readonly List<string> _loadProblems = [];

    public ScreenAnalyzer(ScreenAnalysisSettings settings, string templateBaseDirectory)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        foreach (var indicator in settings.Indicators)
        {
            var path = Path.IsPathRooted(indicator.Template) ? indicator.Template : Path.Combine(templateBaseDirectory, indicator.Template);
            if (!File.Exists(path))
            {
                _loadProblems.Add($"Indicator '{indicator.Name}': template not found ({path}).");
                continue;
            }

            var template = Cv2.ImRead(path, ImreadModes.Color);
            if (template.Empty())
            {
                template.Dispose();
                _loadProblems.Add($"Indicator '{indicator.Name}': not a readable image ({path}).");
                continue;
            }

            _indicators.Add((indicator, template));
        }
    }

    /// <summary>Analyses one BGR frame of the client area.</summary>
    public ScreenReading Analyze(Mat frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        var bars = new Dictionary<string, double>(StringComparer.Ordinal);
        var indicators = new Dictionary<string, bool>(StringComparer.Ordinal);
        var problems = new List<string>(_loadProblems);
        var bounds = new Rect(0, 0, frame.Width, frame.Height);

        foreach (var bar in _settings.Bars)
        {
            var region = ToRect(bar.Region);
            if (!Contains(bounds, region))
            {
                problems.Add($"Bar '{bar.Field}': region {Describe(region)} is outside the {frame.Width}x{frame.Height} client area.");
                continue;
            }

            using var roi = new Mat(frame, region);
            bars[bar.Field] = Math.Round(FillRatio(roi, bar), 4);
        }

        foreach (var (indicator, template) in _indicators)
        {
            var region = indicator.Region is { Width: > 0, Height: > 0 } ? ToRect(indicator.Region) : bounds;
            if (!Contains(bounds, region) || region.Width < template.Width || region.Height < template.Height)
            {
                problems.Add($"Indicator '{indicator.Name}': region {Describe(region)} is outside the client area or smaller than its template.");
                continue;
            }

            using var roi = new Mat(frame, region);
            using var scores = new Mat();
            Cv2.MatchTemplate(roi, template, scores, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scores, out _, out var best, out _, out _);
            indicators[indicator.Name] = !double.IsNaN(best) && best >= indicator.Threshold;
        }

        return new ScreenReading(bars, indicators, problems);
    }

    public void Dispose()
    {
        foreach (var (_, template) in _indicators)
        {
            template.Dispose();
        }
    }

    /// <summary>Fill ratio 0..1 of one bar region (BGR).</summary>
    internal static double FillRatio(Mat bgr, BarSettings bar)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
        using var mask = ColourMask(hsv, bar);

        var horizontal = bar.Direction is BarDirection.LeftToRight or BarDirection.RightToLeft;
        var cross = horizontal ? mask.Height : mask.Width;

        // One pass: the sum of each column (horizontal bar) or row (vertical bar) of the 0/255 mask.
        using var sums = new Mat();
        Cv2.Reduce(mask, sums, horizontal ? ReduceDimension.Row : ReduceDimension.Column, ReduceTypes.Sum, MatType.CV_32S);
        sums.GetArray(out int[] lineSums);

        var needed = Math.Ceiling(bar.MinLineCoverage * cross) * 255;
        var length = lineSums.Length;
        var lastFilled = -1;
        for (var i = 0; i < length; i++)
        {
            // i counts along the fill direction from where the bar starts filling; line is the column/row in the image.
            var line = bar.Direction is BarDirection.LeftToRight or BarDirection.TopToBottom ? i : length - 1 - i;
            if (lineSums[line] >= needed)
            {
                lastFilled = i;
            }
        }

        return (lastFilled + 1) / (double)length;
    }

    private static Mat ColourMask(Mat hsv, BarSettings bar)
    {
        var mask = new Mat();
        if (bar.HueMin <= bar.HueMax)
        {
            Cv2.InRange(hsv, new Scalar(bar.HueMin, bar.SaturationMin, bar.ValueMin), new Scalar(bar.HueMax, bar.SaturationMax, bar.ValueMax), mask);
            return mask;
        }

        // The hue range wraps around red (e.g. 170..10): the union of 170..179 and 0..10.
        using var upper = new Mat();
        using var lower = new Mat();
        Cv2.InRange(hsv, new Scalar(bar.HueMin, bar.SaturationMin, bar.ValueMin), new Scalar(179, bar.SaturationMax, bar.ValueMax), upper);
        Cv2.InRange(hsv, new Scalar(0, bar.SaturationMin, bar.ValueMin), new Scalar(bar.HueMax, bar.SaturationMax, bar.ValueMax), lower);
        Cv2.BitwiseOr(upper, lower, mask);
        return mask;
    }

    private static Rect ToRect(RegionSettings region) => new(region.X, region.Y, region.Width, region.Height);

    private static bool Contains(Rect outer, Rect inner) =>
        inner.Width > 0 && inner.Height > 0 && inner.X >= outer.X && inner.Y >= outer.Y && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;

    private static string Describe(Rect r) => $"{r.X},{r.Y} {r.Width}x{r.Height}";
}
