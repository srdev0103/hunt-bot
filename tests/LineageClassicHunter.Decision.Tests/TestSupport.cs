using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Decision.Configuration;
using Microsoft.Extensions.Options;

using GameStateModel = LineageClassicHunter.Abstractions.GameState.GameState;

namespace LineageClassicHunter.Decision.Tests;

internal static class World
{
    public const int Map = 4;

    public static readonly DateTimeOffset T0 = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    public static readonly WorldPosition Player = new(100, 100, Map);

    public static TrackedMonster Monster(
        long id,
        double x,
        double y,
        string name = "Orc",
        double? hp = 1.0,
        bool alive = true,
        TrackSources sources = TrackSources.GameState,
        double confidence = 1.0,
        DateTimeOffset? lastSeen = null,
        int map = Map) =>
        new(id, id + 1000, name, new WorldPosition(x, y, map), WorldVelocity.Zero, hp, alive, sources, T0, lastSeen ?? T0, 0, confidence);

    public static GameStateModel State(int hp = 1000, int maxHp = 1000, int mp = 300, int maxMp = 300, WorldPosition? position = null, GameStateStatus status = GameStateStatus.Ready) =>
        GameStateModel.Initial with
        {
            Sequence = 1,
            Status = status,
            Player = new PlayerState { Hp = hp, MaxHp = maxHp, Mp = mp, MaxMp = maxMp, Position = position ?? Player },
        };

    public static TrackingSnapshot Tracking(params TrackedMonster[] monsters) => new(1, T0, monsters);

    public static IOptions<DecisionSettings> Settings(Action<DecisionSettings>? configure = null)
    {
        var settings = new DecisionSettings();
        configure?.Invoke(settings);
        return Options.Create(settings);
    }
}
