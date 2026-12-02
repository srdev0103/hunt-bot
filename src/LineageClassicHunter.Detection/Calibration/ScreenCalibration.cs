using System.IO;
using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.Detection.Capture;
using OpenCvSharp;

namespace LineageClassicHunter.Detection.Calibration;

/// <summary>
/// Default <see cref="IScreenCalibration"/>: captures the game window with the detection's own screen capture and
/// estimates bar colours with OpenCV's HSV conversion, exactly as the screen analysis reads them.
/// </summary>
/// <remarks>
/// <b>Bar colour estimate.</b> Pixels with saturation and value of at least <see cref="ColouredMinimum"/> count as
/// coloured (text, borders and the dark background do not). The hue range is the narrowest circular window of hues that
/// holds <see cref="HueMassFraction"/> of the coloured pixels (wrapping around red), plus <see cref="HueMargin"/>. The
/// saturation and value minimums are a low percentile of the pixels in that hue range, minus a margin, so a slightly darker
/// bar still matches. The region should be selected while the bar is full.
/// </remarks>
internal sealed class ScreenCalibration(IWindowTracker windows, IScreenCapture capture) : IScreenCalibration
{
    internal const int ColouredMinimum = 60;
    internal const double MinColouredFraction = 0.2;
    internal const double HueMassFraction = 0.97;
    internal const int HueMargin = 3;
    internal const int MaxHueWidth = 60;
    internal const int SaturationValueMargin = 15;
    internal const int SaturationValueFloor = 40;

    public CalibrationCapture CaptureGameWindow()
    {
        var snapshot = windows.Current;
        if (snapshot.Status != GameWindowStatus.Available || snapshot.Window is not { } window)
        {
            return CalibrationCapture.Failed(snapshot.Detail ?? $"Game window: {snapshot.Status}.");
        }

        if (window.State == GameWindowState.Minimized)
        {
            return CalibrationCapture.Failed("The game window is minimized.");
        }

        if (window.ClientBounds.IsEmpty)
        {
            return CalibrationCapture.Failed("The game window has no client area.");
        }

        using var image = capture.Capture(window.ClientBounds);
        if (image is null || image.Empty())
        {
            return CalibrationCapture.Failed("The screen could not be captured.");
        }

        return new CalibrationCapture(ToFrame(image), null);
    }

    public BarColourRange? EstimateBarColour(CapturedFrame frame, ScreenRectangle region)
    {
        ArgumentNullException.ThrowIfNull(frame);
        RequireInside(frame, region);

        using var image = ToMat(frame);
        using var crop = new Mat(image, new Rect(region.X, region.Y, region.Width, region.Height));
        using var hsv = new Mat();
        Cv2.CvtColor(crop, hsv, ColorConversionCodes.BGR2HSV);
        var pixels = Bytes(hsv);
        var total = region.Width * region.Height;

        var histogram = new int[180];
        var coloured = 0;
        for (var i = 0; i < pixels.Length; i += 3)
        {
            if (pixels[i + 1] >= ColouredMinimum && pixels[i + 2] >= ColouredMinimum)
            {
                histogram[pixels[i]]++;
                coloured++;
            }
        }

        if (coloured < total * MinColouredFraction)
        {
            return null;
        }

        var (hueMin, hueMax) = HueRange(histogram, coloured);
        bool InHue(byte hue) => hueMin <= hueMax ? hue >= hueMin && hue <= hueMax : hue >= hueMin || hue <= hueMax;

        var saturations = new List<int>(coloured);
        var values = new List<int>(coloured);
        for (var i = 0; i < pixels.Length; i += 3)
        {
            if (pixels[i + 1] >= ColouredMinimum && pixels[i + 2] >= ColouredMinimum && InHue(pixels[i]))
            {
                saturations.Add(pixels[i + 1]);
                values.Add(pixels[i + 2]);
            }
        }

        var saturationMin = Math.Max(SaturationValueFloor, Percentile(saturations, 0.05) - SaturationValueMargin);
        var valueMin = Math.Max(SaturationValueFloor, Percentile(values, 0.05) - SaturationValueMargin);

        var matching = 0;
        for (var i = 0; i < pixels.Length; i += 3)
        {
            if (InHue(pixels[i]) && pixels[i + 1] >= saturationMin && pixels[i + 2] >= valueMin)
            {
                matching++;
            }
        }

        return new BarColourRange(hueMin, hueMax, saturationMin, 255, valueMin, 255, Math.Round((double)matching / total, 3));
    }

    public void SaveRegion(CapturedFrame frame, ScreenRectangle region, string path)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        RequireInside(frame, region);

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var image = ToMat(frame);
        using var crop = new Mat(image, new Rect(region.X, region.Y, region.Width, region.Height));
        if (!Cv2.ImWrite(path, crop))
        {
            throw new IOException($"Could not write the image '{path}'.");
        }
    }

    /// <summary>The narrowest circular hue range that holds <see cref="HueMassFraction"/> of the pixels (plus the margin).</summary>
    internal static (int Min, int Max) HueRange(int[] histogram, int count)
    {
        int At(int hue) => histogram[((hue % 180) + 180) % 180];

        // The narrowest circular window (up to MaxHueWidth hues) holding the target share; at the widest, the fullest one.
        int low = 0, high = 0;
        for (var width = 1; width <= MaxHueWidth; width++)
        {
            var bestMass = -1;
            for (var start = 0; start < 180; start++)
            {
                var mass = 0;
                for (var h = start; h < start + width; h++)
                {
                    mass += At(h);
                }

                if (mass > bestMass)
                {
                    (bestMass, low, high) = (mass, start, start + width - 1);
                }
            }

            if (bestMass >= count * HueMassFraction)
            {
                break;
            }
        }

        low -= HueMargin;
        high += HueMargin;
        if (high - low >= 179)
        {
            return (0, 179);
        }

        return (((low % 180) + 180) % 180, ((high % 180) + 180) % 180);
    }

    private static int Percentile(List<int> values, double fraction)
    {
        values.Sort();
        return values[(int)Math.Floor(fraction * (values.Count - 1))];
    }

    private static void RequireInside(CapturedFrame frame, ScreenRectangle region)
    {
        if (!frame.Contains(region))
        {
            throw new ArgumentException($"The region {region} is not inside the {frame.Width}×{frame.Height} frame.", nameof(region));
        }
    }

    private static CapturedFrame ToFrame(Mat image)
    {
        using var bgr = new Mat();
        if (image.Channels() == 4)
        {
            Cv2.CvtColor(image, bgr, ColorConversionCodes.BGRA2BGR);
        }
        else
        {
            image.CopyTo(bgr);
        }

        return new CapturedFrame(bgr.Width, bgr.Height, Bytes(bgr));
    }

    private static Mat ToMat(CapturedFrame frame)
    {
        if (frame.Bgr.Length != frame.Width * frame.Height * 3)
        {
            throw new ArgumentException("The frame's pixel buffer does not match its size.", nameof(frame));
        }

        var image = new Mat(frame.Height, frame.Width, MatType.CV_8UC3);
        Marshal.Copy(frame.Bgr, 0, image.Data, frame.Bgr.Length);
        return image;
    }

    /// <summary>The pixels of a 3-channel 8-bit image, row by row without padding.</summary>
    private static byte[] Bytes(Mat image)
    {
        using var continuous = image.Clone(); // A crop is a view with the parent's row stride; a clone is continuous.
        var bytes = new byte[continuous.Width * continuous.Height * 3];
        Marshal.Copy(continuous.Data, bytes, 0, bytes.Length);
        return bytes;
    }
}
