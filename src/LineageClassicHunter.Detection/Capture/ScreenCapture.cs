using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.Geometry;
using OpenCvSharp;

namespace LineageClassicHunter.Detection.Capture;

/// <summary>Captures a screen rectangle as a BGR image.</summary>
internal interface IScreenCapture
{
    /// <summary>Returns the pixels of <paramref name="area"/> (physical screen pixels), or null on failure.</summary>
    Mat? Capture(ScreenRectangle area);
}

/// <summary>
/// GDI capture: copies the area from the desktop device context (BitBlt) and reads it with GetDIBits.
/// </summary>
/// <remarks>
/// The desktop DC shows the composed screen, so this works for DirectX and GDI games alike, but only for the part
/// of the window that is actually visible. That is why detection by default requires the game window to be in the foreground.
/// The application is Per-Monitor-V2 DPI aware, so the coordinates are physical pixels, matching the window tracker.
/// </remarks>
internal sealed partial class GdiScreenCapture : IScreenCapture
{
    private const uint SrcCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;
    private const uint DibRgbColors = 0;

    public unsafe Mat? Capture(ScreenRectangle area)
    {
        if (area.IsEmpty)
        {
            return null;
        }

        var screenDc = GetDC(0);
        if (screenDc == 0)
        {
            return null;
        }

        var memoryDc = CreateCompatibleDC(screenDc);
        var bitmap = CreateCompatibleBitmap(screenDc, area.Width, area.Height);
        var previous = SelectObject(memoryDc, bitmap);
        try
        {
            if (!BitBlt(memoryDc, 0, 0, area.Width, area.Height, screenDc, area.X, area.Y, SrcCopy | CaptureBlt))
            {
                return null;
            }

            SelectObject(memoryDc, previous); // A bitmap must not be selected into a DC during GetDIBits.

            var header = new BitmapInfoHeader
            {
                Size = (uint)sizeof(BitmapInfoHeader),
                Width = area.Width,
                Height = -area.Height, // Negative: top-down rows, like OpenCV.
                Planes = 1,
                BitCount = 32,
            };

            var bgra = new Mat(area.Height, area.Width, MatType.CV_8UC4);
            var lines = GetDIBits(memoryDc, bitmap, 0, (uint)area.Height, (void*)bgra.Data, ref header, DibRgbColors);
            if (lines != area.Height)
            {
                bgra.Dispose();
                return null;
            }

            var bgr = new Mat();
            Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
            bgra.Dispose();
            return bgr;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memoryDc);
            _ = ReleaseDC(0, screenDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint hWnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint hWnd, nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleBitmap(nint hdc, int width, int height);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint hdc, nint obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint rop);

    [LibraryImport("gdi32.dll")]
    private static unsafe partial int GetDIBits(nint hdc, nint bitmap, uint start, uint lines, void* bits, ref BitmapInfoHeader info, uint usage);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint hdc);
}
