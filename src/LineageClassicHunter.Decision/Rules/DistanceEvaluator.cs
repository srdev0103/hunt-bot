using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Decision.Configuration;

namespace LineageClassicHunter.Decision.Rules;

/// <summary>Distance evaluation between world positions.</summary>
internal static class DistanceEvaluator
{
    /// <summary>Distance by the given metric, or null when the positions are on different known maps.</summary>
    public static double? Measure(WorldPosition from, WorldPosition to, DistanceMetric metric)
    {
        if (from.MapId is not null && to.MapId is not null && from.MapId != to.MapId)
        {
            return null;
        }

        var dx = Math.Abs(to.X - from.X);
        var dy = Math.Abs(to.Y - from.Y);
        return metric switch
        {
            DistanceMetric.Chebyshev => Math.Max(dx, dy),
            DistanceMetric.Manhattan => dx + dy,
            _ => Math.Sqrt((dx * dx) + (dy * dy)),
        };
    }
}
