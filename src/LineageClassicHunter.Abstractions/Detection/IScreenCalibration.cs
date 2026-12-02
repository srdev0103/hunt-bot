using LineageClassicHunter.Abstractions.Geometry;

namespace LineageClassicHunter.Abstractions.Detection;

/// <summary>A captured image of the game's client area: 24-bit BGR pixels, rows of <c>Width × 3</c> bytes, top row first.</summary>
public sealed record CapturedFrame(int Width, int Height, byte[] Bgr)
{
    /// <summary>Whether <paramref name="region"/> (client-area pixels) lies completely inside the frame and is not empty.</summary>
    public bool Contains(ScreenRectangle region) =>
        !region.IsEmpty && region.X >= 0 && region.Y >= 0 && region.X + region.Width <= Width && region.Y + region.Height <= Height;
}

/// <summary>Result of <see cref="IScreenCalibration.CaptureGameWindow"/>: a frame, or why there is none.</summary>
public sealed record CalibrationCapture(CapturedFrame? Frame, string? Error)
{
    public static CalibrationCapture Failed(string error) => new(null, error);
}

/// <summary>
/// HSV colour range of a status bar, in OpenCV units (hue 0–179, saturation and value 0–255), as used by the screen
/// analysis (<c>ScreenAnalysis:Bars</c>). <see cref="HueMin"/> &gt; <see cref="HueMax"/> means the range wraps around red.
/// </summary>
/// <param name="HueMin">Lowest hue (0–179).</param>
/// <param name="HueMax">Highest hue (0–179); below <paramref name="HueMin"/> when the range wraps around red.</param>
/// <param name="SaturationMin">Lowest saturation (0–255).</param>
/// <param name="SaturationMax">Highest saturation (0–255).</param>
/// <param name="ValueMin">Lowest value/brightness (0–255).</param>
/// <param name="ValueMax">Highest value/brightness (0–255).</param>
/// <param name="Coverage">Fraction (0–1) of the selected pixels that fall inside the range.</param>
public sealed record BarColourRange(int HueMin, int HueMax, int SaturationMin, int SaturationMax, int ValueMin, int ValueMax, double Coverage);

/// <summary>
/// Calibration support for the screen path (Module 5): captures the game window and turns a selected rectangle into a
/// detection template or a status bar's colour range, with the same image processing the detection and screen analysis use.
/// Read-only towards the game: it only captures what is visible on screen.
/// </summary>
public interface IScreenCalibration
{
    /// <summary>Captures the game window's client area (it must be visible, ideally in the foreground).</summary>
    CalibrationCapture CaptureGameWindow();

    /// <summary>
    /// Estimates the colour range of a bar from <paramref name="region"/> (client-area pixels), which should be selected
    /// while the bar is full. Null when the region contains too few coloured pixels to describe a bar.
    /// </summary>
    BarColourRange? EstimateBarColour(CapturedFrame frame, ScreenRectangle region);

    /// <summary>Saves <paramref name="region"/> of <paramref name="frame"/> as an image file (PNG) at <paramref name="path"/>.</summary>
    /// <exception cref="ArgumentException">The region is outside the frame.</exception>
    /// <exception cref="IOException">The file could not be written.</exception>
    void SaveRegion(CapturedFrame frame, ScreenRectangle region, string path);
}
