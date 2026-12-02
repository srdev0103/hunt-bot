using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.IntegrationTests.Harness;

/// <summary>
/// A tiny scripted game that reacts to the application's input, supplied through the public
/// <see cref="IGameStateDataProvider"/> contract (with the highest priority, so it is "the game").
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A left click within <see cref="HitRadius"/> tiles of a living monster's feet hits it (attack).</item>
/// <item>Any other left click moves the player up to <see cref="MoveStep"/> tiles towards the clicked ground (move).</item>
/// <item>The heal key restores full HP.</item>
/// </list>
/// Clicks are converted back to world positions with the same <see cref="ScreenProjection"/> the application uses, so
/// a hunt only succeeds if the application aims its clicks correctly.
/// </remarks>
internal sealed class ScriptedWorld : IGameStateDataProvider
{
    public const int MapId = 4;
    public const int MaxHp = 1000;

    private readonly Lock _sync = new();
    private readonly Dictionary<long, Monster> _monsters = [];
    private double _playerX = 32_800;
    private double _playerY = 32_800;
    private int _hp = MaxHp;
    private bool _available = true;

    public string Name => "Scripted world";

    public GameDataSourceKind Kind => GameDataSourceKind.Memory;

    public int Priority => 1_000;

    public ScreenProjection Projection { get; set; } = new();

    public ScreenRectangle Client { get; set; } = FakeGameWindow.Client;

    public ushort HealScanCode { get; set; }

    public double DamagePerHit { get; set; } = 0.34;

    public double HitRadius { get; set; } = 0.5;

    public double MoveStep { get; set; } = 3;

    /// <summary>False hides monster HP from the application (like a visual-only track or a memory table without HP).</summary>
    public bool ReportMonsterHp { get; set; } = true;

    /// <summary>True removes a monster from the world the moment it dies (like clients that drop dead objects at once).</summary>
    public bool RemoveDeadMonsters { get; set; }

    public int Hits { get; private set; }

    public int Moves { get; private set; }

    public int Heals { get; private set; }

    /// <summary>Monsters removed because they died (only with <see cref="RemoveDeadMonsters"/>).</summary>
    public int Kills { get; private set; }

    public bool Available
    {
        get { lock (_sync) { return _available; } }
        set
        {
            lock (_sync)
            {
                _available = value;
            }

            Changed?.Invoke();
        }
    }

    /// <summary>Raised (outside the world's lock) after anything in the world changed; exposures re-publish then.</summary>
    public event Action? Changed;

    /// <summary>A consistent copy of the world, for exposures that present it to the application (memory, screen).</summary>
    public WorldSnapshot Snapshot()
    {
        lock (_sync)
        {
            return new WorldSnapshot(
                _available,
                _hp,
                _playerX,
                _playerY,
                [.. _monsters.Values.OrderBy(m => m.Id).Select(m => new MonsterView(m.Id, m.Name, m.X, m.Y, Math.Max(0, m.HpRatio)))]);
        }
    }

    public WorldPosition PlayerPosition
    {
        get { lock (_sync) { return new WorldPosition(_playerX, _playerY, MapId); } }
    }

    public int AliveMonsters
    {
        get { lock (_sync) { return _monsters.Values.Count(m => m.HpRatio > 0); } }
    }

    /// <summary>Adds a monster <paramref name="dx"/>, <paramref name="dy"/> tiles from the player.</summary>
    public void AddMonster(long id, string name, double dx, double dy)
    {
        lock (_sync)
        {
            _monsters[id] = new Monster(id, name, _playerX + dx, _playerY + dy, 1.0);
        }

        Changed?.Invoke();
    }

    /// <summary>Adds <paramref name="count"/> monsters spread over a square of the given radius (performance tests).</summary>
    public void AddMonsters(int count, double radius, int seed = 7)
    {
        var random = new Random(seed);
        for (var i = 1; i <= count; i++)
        {
            AddMonster(10_000 + i, "Orc", (random.NextDouble() * 2 - 1) * radius, (random.NextDouble() * 2 - 1) * radius);
        }
    }

    /// <summary>Removes a monster at once (despawn, or it walked out of the client's object list).</summary>
    public void RemoveMonster(long id)
    {
        lock (_sync)
        {
            _monsters.Remove(id);
        }

        Changed?.Invoke();
    }

    public void SetPlayerHp(int hp)
    {
        lock (_sync)
        {
            _hp = hp;
        }

        Changed?.Invoke();
    }

    public GameStateContribution Collect()
    {
        lock (_sync)
        {
            if (!_available)
            {
                return GameStateContribution.Unavailable(Name, Kind, "The scripted world is offline.");
            }

            var client = new ClientState(true, FakeGameWindow.ProcessId, ProcessBitness.Bit64, true, Client, true, false, true);
            var player = new PlayerState
            {
                Name = "Tester",
                Level = 30,
                Hp = _hp,
                MaxHp = MaxHp,
                Mp = 100,
                MaxMp = 100,
                Position = new WorldPosition(_playerX, _playerY, MapId),
            };
            var monsters = _monsters.Values
                .Select(m => new MonsterState(m.Id, m.Name, new WorldPosition(m.X, m.Y, MapId), ReportMonsterHp ? Math.Max(0, m.HpRatio) : null, m.HpRatio > 0))
                .ToArray();
            return new GameStateContribution(Name, Kind, true, client, player, monsters, [], null);
        }
    }

    /// <summary>A left click at a screen point (called by <see cref="RecordingInputSender"/>).</summary>
    public void OnLeftClick(ScreenPoint point)
    {
        ApplyLeftClick(point);
        Changed?.Invoke();
    }

    /// <summary>A key press by scan code (called by <see cref="RecordingInputSender"/>).</summary>
    public void OnKeyDown(ushort scanCode)
    {
        ApplyKeyDown(scanCode);
        Changed?.Invoke();
    }

    private void ApplyLeftClick(ScreenPoint point)
    {
        lock (_sync)
        {
            var (anchorX, anchorY) = Projection.PlayerAnchor(Client.Width, Client.Height);
            var (dx, dy) = Projection.ToWorldOffset(point.X - Client.X - anchorX, point.Y - Client.Y - anchorY);
            var targetX = _playerX + dx;
            var targetY = _playerY + dy;

            var hit = _monsters.Values
                .Where(m => m.HpRatio > 0)
                .Select(m => (Monster: m, Distance: Math.Sqrt(Math.Pow(m.X - targetX, 2) + Math.Pow(m.Y - targetY, 2))))
                .Where(c => c.Distance <= HitRadius)
                .OrderBy(c => c.Distance)
                .Select(c => c.Monster)
                .FirstOrDefault();
            if (hit is not null)
            {
                var damaged = hit with { HpRatio = Math.Round(hit.HpRatio - DamagePerHit, 3) };
                if (RemoveDeadMonsters && damaged.HpRatio <= 0)
                {
                    _monsters.Remove(hit.Id);
                    Kills++;
                }
                else
                {
                    _monsters[hit.Id] = damaged;
                }

                Hits++;
                return;
            }

            var length = Math.Sqrt((dx * dx) + (dy * dy));
            if (length > 0)
            {
                var step = Math.Min(length, MoveStep);
                _playerX += dx / length * step;
                _playerY += dy / length * step;
            }

            Moves++;
        }
    }

    private void ApplyKeyDown(ushort scanCode)
    {
        lock (_sync)
        {
            if (scanCode == HealScanCode && _hp > 0)
            {
                _hp = MaxHp;
                Heals++;
            }
        }
    }

    private sealed record Monster(long Id, string Name, double X, double Y, double HpRatio);
}

/// <summary>A monster as the world presents it (HP ratio 0 = dead).</summary>
internal sealed record MonsterView(long Id, string Name, double X, double Y, double HpRatio);

/// <summary>A consistent copy of the scripted world.</summary>
internal sealed record WorldSnapshot(bool Available, int Hp, double PlayerX, double PlayerY, IReadOnlyList<MonsterView> Monsters);
