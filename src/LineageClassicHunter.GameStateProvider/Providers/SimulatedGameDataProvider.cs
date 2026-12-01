using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.GameStateProvider.Configuration;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.GameStateProvider.Providers;

/// <summary>
/// Mock data provider (spec: "Mock Game State Provider"): a deterministic simulated game world. Every value is a
/// pure function of elapsed time and the seed, so later modules (Decision, Hunting) can be developed and tested
/// reproducibly without the game. Only used when <see cref="GameStateSettings.DataSource"/> is Simulation.
/// </summary>
internal sealed class SimulatedGameDataProvider : IGameStateDataProvider
{
    public const string PlayerName = "Simulated Knight";
    public const int MaxHp = 1000;
    public const int MaxMp = 300;
    public const int MapId = 4;
    public static readonly WorldPosition Center = new(32_800, 32_800, MapId);

    private readonly TimeProvider _timeProvider;
    private readonly DateTimeOffset _start;
    private readonly SimulatedMonster[] _monsters;

    public SimulatedGameDataProvider(IOptions<GameStateSettings> settings, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _timeProvider = timeProvider;
        _start = timeProvider.GetUtcNow();

        var random = new Random(settings.Value.SimulationSeed);
        _monsters = [.. Enumerable.Range(1, settings.Value.SimulatedMonsterCount).Select(id => new SimulatedMonster(
            Id: id,
            Name: MonsterNames[(id - 1) % MonsterNames.Length],
            Anchor: new WorldPosition(Center.X + random.Next(-15, 16), Center.Y + random.Next(-15, 16), MapId),
            Radius: 1 + (random.NextDouble() * 3),
            Phase: random.NextDouble() * Math.Tau,
            LifeSeconds: 20 + random.Next(0, 40)))];
    }

    private static readonly string[] MonsterNames = ["Orc", "Goblin", "Skeleton", "Werewolf", "Dwarf"];

    public string Name => "Simulation";

    public GameDataSourceKind Kind => GameDataSourceKind.Simulation;

    public int Priority => 0;

    /// <summary>Simulated seconds since the provider was created.</summary>
    public double ElapsedSeconds => (_timeProvider.GetUtcNow() - _start).TotalSeconds;

    public GameStateContribution Collect()
    {
        var t = ElapsedSeconds;

        var client = new ClientState(true, null, ProcessBitness.Unknown, true, new ScreenRectangle(0, 0, 1024, 768), true, false, true);

        // HP oscillates between 70% and 100% with a 30 s period; MP between 40% and 100% with a 20 s period.
        var player = new PlayerState
        {
            Name = PlayerName,
            Level = 30,
            MaxHp = MaxHp,
            Hp = (int)Math.Round(MaxHp * (0.85 + (0.15 * Math.Cos(t * Math.Tau / 30)))),
            MaxMp = MaxMp,
            Mp = (int)Math.Round(MaxMp * (0.70 + (0.30 * Math.Cos(t * Math.Tau / 20)))),
            Position = new WorldPosition(Center.X + (5 * Math.Cos(t / 10)), Center.Y + (5 * Math.Sin(t / 10)), MapId),
        };

        var monsters = _monsters.Select(m => m.At(t)).ToArray();
        return new GameStateContribution(Name, Kind, true, client, player, monsters, [], null);
    }

    private sealed record SimulatedMonster(long Id, string Name, WorldPosition Anchor, double Radius, double Phase, int LifeSeconds)
    {
        /// <summary>Wanders in a circle; HP falls linearly over its life, then it respawns at full HP.</summary>
        public MonsterState At(double t)
        {
            var angle = Phase + (t / 4);
            var position = new WorldPosition(Anchor.X + (Radius * Math.Cos(angle)), Anchor.Y + (Radius * Math.Sin(angle)), Anchor.MapId);
            var life = (t + (Phase * LifeSeconds)) % (LifeSeconds + 5);
            var hpRatio = life < LifeSeconds ? 1 - (life / LifeSeconds) : 0;
            return new MonsterState(Id, Name, position, Math.Round(hpRatio, 3), hpRatio > 0);
        }
    }
}
