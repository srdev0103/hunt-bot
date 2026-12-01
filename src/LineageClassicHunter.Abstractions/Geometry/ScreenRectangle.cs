namespace LineageClassicHunter.Abstractions.Geometry;

/// <summary>
/// A rectangle in physical screen pixels (the application is Per-Monitor V2 DPI aware).
/// </summary>
public readonly record struct ScreenRectangle(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public long Area => IsEmpty ? 0 : (long)Width * Height;
}
