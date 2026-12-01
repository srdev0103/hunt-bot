using LineageClassicHunter.Abstractions.Geometry;
using OpenCvSharp;

namespace LineageClassicHunter.Detection.Vision;

/// <summary>A loaded template image (owned; dispose to release native memory).</summary>
internal sealed class LoadedTemplate(string label, Mat image, double threshold) : IDisposable
{
    public string Label { get; } = label;

    public Mat Image { get; } = image;

    public double Threshold { get; } = threshold;

    public void Dispose() => Image.Dispose();
}

/// <summary>A raw match before world projection.</summary>
internal sealed record TemplateMatch(string Label, ScreenRectangle Bounds, double Confidence);

/// <summary>
/// Deterministic multi-instance template matching with OpenCV.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item><c>matchTemplate</c> with <c>TM_CCOEFF_NORMED</c> computes a correlation score in −1..1 for every
/// position: 1 means a pixel-perfect match, and the score is insensitive to uniform brightness changes.</item>
/// <item>Repeatedly take the global maximum (<c>minMaxLoc</c>). If it is above the template threshold it is a match;
/// then blank a template-sized area around it in the score map so the same object is not reported twice.</item>
/// <item>Across templates, non-maximum suppression drops boxes that overlap a better match by more than the overlap threshold.</item>
/// </list>
/// </remarks>
internal static class TemplateMatcher
{
    public static List<TemplateMatch> Match(Mat frame, IReadOnlyList<LoadedTemplate> templates, int maxPerTemplate, double overlapThreshold)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(templates);

        var matches = new List<TemplateMatch>();
        foreach (var template in templates)
        {
            if (template.Image.Width > frame.Width || template.Image.Height > frame.Height)
            {
                continue; // Cannot match a template larger than the frame.
            }

            using var scores = new Mat();
            Cv2.MatchTemplate(frame, template.Image, scores, TemplateMatchModes.CCoeffNormed);

            for (var n = 0; n < maxPerTemplate; n++)
            {
                Cv2.MinMaxLoc(scores, out _, out var best, out _, out var location);
                if (best < template.Threshold || double.IsNaN(best))
                {
                    break;
                }

                matches.Add(new TemplateMatch(
                    template.Label,
                    new ScreenRectangle(location.X, location.Y, template.Image.Width, template.Image.Height),
                    Math.Min(best, 1.0)));

                // Suppress the neighbourhood of this peak (one template size around it).
                var suppress = new Rect(
                    location.X - (template.Image.Width / 2),
                    location.Y - (template.Image.Height / 2),
                    template.Image.Width,
                    template.Image.Height)
                    .Intersect(new Rect(0, 0, scores.Width, scores.Height));
                using var region = new Mat(scores, suppress);
                region.SetTo(new Scalar(-1));
            }
        }

        return SuppressOverlaps(matches, overlapThreshold);
    }

    /// <summary>Greedy non-maximum suppression: best confidence first; ties broken by position for determinism.</summary>
    public static List<TemplateMatch> SuppressOverlaps(IEnumerable<TemplateMatch> matches, double overlapThreshold)
    {
        var kept = new List<TemplateMatch>();
        foreach (var match in matches.OrderByDescending(m => m.Confidence).ThenBy(m => m.Bounds.Y).ThenBy(m => m.Bounds.X).ThenBy(m => m.Label, StringComparer.Ordinal))
        {
            if (kept.All(k => IntersectionOverUnion(k.Bounds, match.Bounds) <= overlapThreshold))
            {
                kept.Add(match);
            }
        }

        return [.. kept.OrderBy(m => m.Bounds.Y).ThenBy(m => m.Bounds.X)];
    }

    public static double IntersectionOverUnion(ScreenRectangle a, ScreenRectangle b)
    {
        var x1 = Math.Max(a.X, b.X);
        var y1 = Math.Max(a.Y, b.Y);
        var x2 = Math.Min(a.X + a.Width, b.X + b.Width);
        var y2 = Math.Min(a.Y + a.Height, b.Y + b.Height);
        var intersection = Math.Max(0L, x2 - x1) * Math.Max(0L, y2 - y1);
        var union = a.Area + b.Area - intersection;
        return union <= 0 ? 0 : (double)intersection / union;
    }
}
