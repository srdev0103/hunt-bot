using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Detection.Configuration;

namespace LineageClassicHunter.Detection.Vision;

/// <summary>
/// Estimates a world position from a screen position, relative to the player (who stands at a known screen point).
/// </summary>
/// <remarks>
/// <para>Isometric (diamond tiles, width W and height H): a screen offset (dx, dy) from the player is</para>
/// <code>
/// worldX = (dx / (W/2) + dy / (H/2)) / 2
/// worldY = (dy / (H/2) - dx / (W/2)) / 2
/// </code>
/// <para>i.e. moving one tile along world X goes right and down by half a tile on screen. Linear: dx / W and dy / H.</para>
/// </remarks>
internal static class ScreenToWorldProjection
{
    public static WorldPosition? Project(ScreenRectangle bounds, ScreenRectangle clientArea, WorldPosition? player, ProjectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (player is not { } origin)
        {
            return null;
        }

        var anchorX = settings.PlayerScreenX ?? (clientArea.Width / 2.0);
        var anchorY = settings.PlayerScreenY ?? (clientArea.Height / 2.0);
        var footX = bounds.X + (bounds.Width / 2.0);
        var footY = bounds.Y + (bounds.Height * settings.FootRatio);
        var (worldDx, worldDy) = ToWorldOffset(footX - anchorX, footY - anchorY, settings);

        return new WorldPosition(origin.X + worldDx, origin.Y + worldDy, origin.MapId);
    }

    public static (double X, double Y) ToWorldOffset(double screenDx, double screenDy, ProjectionSettings settings)
    {
        if (settings.Mode == ProjectionMode.Linear)
        {
            return (screenDx / settings.TileWidth, screenDy / settings.TileHeight);
        }

        var u = screenDx / (settings.TileWidth / 2);
        var v = screenDy / (settings.TileHeight / 2);
        return ((u + v) / 2, (v - u) / 2);
    }
}
