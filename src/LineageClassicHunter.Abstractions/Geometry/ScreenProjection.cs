using LineageClassicHunter.Abstractions.GameState;

namespace LineageClassicHunter.Abstractions.Geometry;

/// <summary>A point in physical screen pixels.</summary>
public readonly record struct ScreenPoint(int X, int Y);

/// <summary>How screen offsets map to world offsets.</summary>
public enum ProjectionMode
{
    /// <summary>Diamond (isometric) tiles of <see cref="ScreenProjection.TileWidth"/> x <see cref="ScreenProjection.TileHeight"/> pixels.</summary>
    Isometric = 0,

    /// <summary>Axis-aligned: <see cref="ScreenProjection.TileWidth"/> / <see cref="ScreenProjection.TileHeight"/> pixels per world unit.</summary>
    Linear,
}

/// <summary>
/// Shared screen ↔ world projection, relative to the player, who stands at a known point of the game's client area.
/// Used by Detection (screen → world) and Automation (world → screen). Bound from the <c>ScreenProjection</c> section.
/// </summary>
/// <remarks>
/// <para>Isometric, tile width W and height H, screen offset (dx, dy) from the player:</para>
/// <code>
/// screen → world:  u = dx / (W/2), v = dy / (H/2);  worldX = (u + v) / 2,  worldY = (v − u) / 2
/// world → screen:  dx = (worldX − worldY) · W/2,     dy = (worldX + worldY) · H/2
/// </code>
/// <para>Linear: worldX = dx / W, worldY = dy / H. All "client" coordinates are relative to the client area's top-left corner.</para>
/// </remarks>
public sealed class ScreenProjection
{
    public const string SectionName = "ScreenProjection";

    public ProjectionMode Mode { get; set; } = ProjectionMode.Isometric;

    public double TileWidth { get; set; } = 64;

    public double TileHeight { get; set; } = 32;

    /// <summary>Player's position in client pixels; null means the client-area centre.</summary>
    public double? PlayerScreenX { get; set; }

    public double? PlayerScreenY { get; set; }

    /// <summary>Where a character stands inside its bounding box, as a fraction of the height from the top (feet ≈ 0.9).</summary>
    public double FootRatio { get; set; } = 0.9;

    /// <summary>The player's point in client coordinates.</summary>
    public (double X, double Y) PlayerAnchor(int clientWidth, int clientHeight) =>
        (PlayerScreenX ?? (clientWidth / 2.0), PlayerScreenY ?? (clientHeight / 2.0));

    public (double X, double Y) ToWorldOffset(double screenDx, double screenDy)
    {
        if (Mode == ProjectionMode.Linear)
        {
            return (screenDx / TileWidth, screenDy / TileHeight);
        }

        var u = screenDx / (TileWidth / 2);
        var v = screenDy / (TileHeight / 2);
        return ((u + v) / 2, (v - u) / 2);
    }

    public (double X, double Y) ToScreenOffset(double worldDx, double worldDy) =>
        Mode == ProjectionMode.Linear
            ? (worldDx * TileWidth, worldDy * TileHeight)
            : ((worldDx - worldDy) * TileWidth / 2, (worldDx + worldDy) * TileHeight / 2);

    /// <summary>World position of a bounding box's foot point, or null when the player position is unknown.</summary>
    public WorldPosition? BoxToWorld(ScreenRectangle boundsInClient, int clientWidth, int clientHeight, WorldPosition? player)
    {
        if (player is not { } origin)
        {
            return null;
        }

        var (anchorX, anchorY) = PlayerAnchor(clientWidth, clientHeight);
        var footX = boundsInClient.X + (boundsInClient.Width / 2.0);
        var footY = boundsInClient.Y + (boundsInClient.Height * FootRatio);
        var (dx, dy) = ToWorldOffset(footX - anchorX, footY - anchorY);
        return new WorldPosition(origin.X + dx, origin.Y + dy, origin.MapId);
    }

    /// <summary>Client point where <paramref name="target"/> stands, or null when on another map.</summary>
    public (double X, double Y)? WorldToClient(WorldPosition target, WorldPosition player, int clientWidth, int clientHeight)
    {
        if (target.MapId is not null && player.MapId is not null && target.MapId != player.MapId)
        {
            return null;
        }

        var (anchorX, anchorY) = PlayerAnchor(clientWidth, clientHeight);
        var (dx, dy) = ToScreenOffset(target.X - player.X, target.Y - player.Y);
        return (anchorX + dx, anchorY + dy);
    }

    /// <summary>Returns validation errors; empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (!Enum.IsDefined(Mode))
        {
            errors.Add($"{SectionName}:Mode must be Isometric or Linear.");
        }

        if (!(TileWidth > 0) || !(TileHeight > 0))
        {
            errors.Add($"{SectionName}: TileWidth and TileHeight must be positive.");
        }

        if (FootRatio is < 0 or > 1)
        {
            errors.Add($"{SectionName}:FootRatio must be between 0 and 1.");
        }

        return errors;
    }
}
