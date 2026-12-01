using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;

namespace LineageClassicHunter.Automation.Execution;

/// <summary>
/// Turns world positions into screen points for clicks. Points are projected relative to the player
/// (<see cref="ScreenProjection"/>), then kept inside the game's client area: a point beyond the edge is pulled back
/// along the line from the player, so the click still leads the character in the right direction.
/// </summary>
internal static class ClickPlanner
{
    /// <summary>Screen point on the monster's body (its feet raised by <paramref name="offsetY"/> pixels).</summary>
    public static ScreenPoint? TargetPoint(WorldPosition target, WorldPosition player, ScreenRectangle client, ScreenProjection projection, int offsetY, int margin)
    {
        var feet = projection.WorldToClient(target, player, client.Width, client.Height);
        return feet is { } point ? ToScreen(point.X, point.Y - offsetY, client, projection, margin) : null;
    }

    /// <summary>Screen point on the ground: <paramref name="stopShort"/> tiles before the target, along the line from the player.</summary>
    public static ScreenPoint? ApproachPoint(WorldPosition target, WorldPosition player, ScreenRectangle client, ScreenProjection projection, double stopShort, int margin)
    {
        var dx = target.X - player.X;
        var dy = target.Y - player.Y;
        var distance = Math.Sqrt((dx * dx) + (dy * dy));
        var scale = distance <= stopShort || distance == 0 ? 0 : (distance - stopShort) / distance;
        var destination = new WorldPosition(player.X + (dx * scale), player.Y + (dy * scale), target.MapId);
        return GroundPoint(destination, player, client, projection, margin);
    }

    /// <summary>Screen point on the ground at a world position.</summary>
    public static ScreenPoint? GroundPoint(WorldPosition destination, WorldPosition player, ScreenRectangle client, ScreenProjection projection, int margin)
    {
        var point = projection.WorldToClient(destination, player, client.Width, client.Height);
        return point is { } p ? ToScreen(p.X, p.Y, client, projection, margin) : null;
    }

    /// <summary>The four corners of the patrol square around <paramref name="home"/>, visited in order.</summary>
    public static IReadOnlyList<WorldPosition> SearchWaypoints(WorldPosition home, double radius) =>
    [
        new(home.X + radius, home.Y - radius, home.MapId),
        new(home.X + radius, home.Y + radius, home.MapId),
        new(home.X - radius, home.Y + radius, home.MapId),
        new(home.X - radius, home.Y - radius, home.MapId),
    ];

    /// <summary>Client point → screen point, pulled inside the client area (minus margin) along the ray from the player.</summary>
    internal static ScreenPoint ToScreen(double clientX, double clientY, ScreenRectangle client, ScreenProjection projection, int margin)
    {
        var (anchorX, anchorY) = projection.PlayerAnchor(client.Width, client.Height);
        double minX = margin, maxX = client.Width - 1 - margin, minY = margin, maxY = client.Height - 1 - margin;
        if (maxX < minX)
        {
            minX = maxX = client.Width / 2.0;
        }

        if (maxY < minY)
        {
            minY = maxY = client.Height / 2.0;
        }

        var dx = clientX - anchorX;
        var dy = clientY - anchorY;
        var t = 1.0;
        if (dx > 0 && clientX > maxX) t = Math.Min(t, (maxX - anchorX) / dx);
        if (dx < 0 && clientX < minX) t = Math.Min(t, (minX - anchorX) / dx);
        if (dy > 0 && clientY > maxY) t = Math.Min(t, (maxY - anchorY) / dy);
        if (dy < 0 && clientY < minY) t = Math.Min(t, (minY - anchorY) / dy);
        t = Math.Max(t, 0);

        var x = Math.Clamp(anchorX + (dx * t), minX, maxX);
        var y = Math.Clamp(anchorY + (dy * t), minY, maxY);
        return new ScreenPoint(client.X + (int)Math.Round(x), client.Y + (int)Math.Round(y));
    }
}
