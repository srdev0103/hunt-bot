using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace LineageClassicHunter.IntegrationTests.Harness;

/// <summary>
/// Presents the <see cref="ScriptedWorld"/> to the application as <b>process memory</b>: a native block inside the test
/// process laid out like a game's data (a player structure behind a pointer, a pointer table of monster structures with a
/// count). The real Windows Integration finds this process by name, and the real Memory Inspection reads the block with
/// <c>ReadProcessMemory</c> through configured pointer paths, exactly as it would read the game. Only this process's own
/// memory is ever read.
/// </summary>
/// <remarks>
/// <code>
/// +0x000  pointer → player structure (+0x100)        "Player.*" fields: "&lt;base&gt;, &lt;offset&gt;" (one dereference)
/// +0x008  pointer → monster table   (+0x200)        Monsters.BasePath: "&lt;base+8&gt;, 0"
/// +0x100  player: Hp i32 @0, MaxHp @4, Mp @8, MaxMp @C, Level @10, MapId @14, X f64 @18, Y f64 @20
/// +0x200  table: 64 entries; entry i → slot i, or null when the slot is free (like a game's object table)
/// +0x400  monster slots, 0x40 each: Id u32 @0, Hp @4, MaxHp @8, MapId @C, X f64 @10, Y f64 @18, Name UTF-16 (12 chars) @20
/// </code>
/// Values are written with aligned stores, so a concurrent read never sees a torn number, and a monster keeps its slot
/// for its whole life, so a concurrent read never sees a present monster missing (the tracker would treat that as gone).
/// </remarks>
internal sealed unsafe class GameMemoryImage : IDisposable
{
    public const int MonsterSlots = 64;
    public const int MonsterNameLength = 12;

    private const int Size = 0x400 + (MonsterSlots * SlotSize);
    private const int PlayerOffset = 0x100;
    private const int TableOffset = 0x200;
    private const int SlotsOffset = 0x400;
    private const int SlotSize = 0x40;

    private readonly ScriptedWorld _world;
    private readonly bool _includeMonsters;
    private readonly bool _includeHp;
    private readonly Lock _sync = new();
    private readonly Dictionary<long, int> _slotOf = [];
    private byte* _base;
    private bool _playerPointerBroken;
    private int? _wrongHp;

    public GameMemoryImage(ScriptedWorld world, bool includeMonsters, bool includeHp = true)
    {
        _world = world;
        _includeMonsters = includeMonsters;
        _includeHp = includeHp;
        _base = (byte*)NativeMemory.AllocZeroed(Size);
        Write<long>(0x000, (long)(_base + PlayerOffset));
        Write<long>(0x008, (long)(_base + TableOffset));
        _world.Changed += Publish;
        Publish();
    }

    public ulong BaseAddress => (ulong)_base;

    /// <summary>The name under which Windows Integration finds "the game" (this test process).</summary>
    public static string ProcessName
    {
        get
        {
            using var current = Process.GetCurrentProcess();
            return current.ProcessName;
        }
    }

    /// <summary>
    /// Configuration that points Windows Integration and Memory Inspection at this image (flat configuration keys).
    /// </summary>
    public IReadOnlyDictionary<string, string?> Settings()
    {
        var b = BaseAddress;
        string Hex(ulong value) => value.ToString("X", CultureInfo.InvariantCulture);
        string PlayerPath(int offset) => $"{Hex(b)}, {offset:X}";

        var settings = new Dictionary<string, string?>
        {
            ["WindowsIntegration:GameProcessNames:0"] = ProcessName,
            ["MemoryInspection:Enabled"] = "true",
            ["MemoryInspection:PollingIntervalMilliseconds"] = "50",
        };

        var hpFields = new (string Name, int Offset, string Type, double? Min, double? Max)[]
        {
            ("Player.Hp", 0x0, "Int32", 0, 100_000),
            ("Player.MaxHp", 0x4, "Int32", 1, 100_000),
        };
        var otherFields = new (string Name, int Offset, string Type, double? Min, double? Max)[]
        {
            ("Player.Mp", 0x8, "Int32", 0, 100_000),
            ("Player.MaxMp", 0xC, "Int32", 0, 100_000),
            ("Player.Level", 0x10, "Int32", 1, 200),
            ("Player.MapId", 0x14, "Int32", 0, 100_000),
            ("Player.X", 0x18, "Double", 0, 1_000_000),
            ("Player.Y", 0x20, "Double", 0, 1_000_000),
        };
        (string Name, int Offset, string Type, double? Min, double? Max)[] fields = _includeHp ? [.. hpFields, .. otherFields] : otherFields;
        for (var i = 0; i < fields.Length; i++)
        {
            var (name, offset, type, min, max) = fields[i];
            settings[$"MemoryInspection:Fields:{i}:Name"] = name;
            settings[$"MemoryInspection:Fields:{i}:Path"] = PlayerPath(offset);
            settings[$"MemoryInspection:Fields:{i}:Type"] = type;
            settings[$"MemoryInspection:Fields:{i}:Min"] = min?.ToString(CultureInfo.InvariantCulture);
            settings[$"MemoryInspection:Fields:{i}:Max"] = max?.ToString(CultureInfo.InvariantCulture);
        }

        if (_includeMonsters)
        {
            const string c = "MemoryInspection:Collections:0";
            settings[$"{c}:Name"] = "Monsters";
            settings[$"{c}:Layout"] = "PointerArray";
            settings[$"{c}:BasePath"] = $"{Hex(b + 0x8)}, 0";
            settings[$"{c}:MaxCount"] = MonsterSlots.ToString(CultureInfo.InvariantCulture); // No count: free slots are null entries.
            settings[$"{c}:SkipNullEntries"] = "true";
            var monsterFields = new (string Name, int Offset, string Type, int Length)[]
            {
                ("Id", 0x0, "UInt32", 0),
                ("Hp", 0x4, "Int32", 0),
                ("MaxHp", 0x8, "Int32", 0),
                ("MapId", 0xC, "Int32", 0),
                ("X", 0x10, "Double", 0),
                ("Y", 0x18, "Double", 0),
                ("Name", 0x20, "Utf16String", MonsterNameLength),
            };
            for (var i = 0; i < monsterFields.Length; i++)
            {
                var (name, offset, type, length) = monsterFields[i];
                settings[$"{c}:Fields:{i}:Name"] = name;
                settings[$"{c}:Fields:{i}:Offset"] = offset.ToString("X", CultureInfo.InvariantCulture);
                settings[$"{c}:Fields:{i}:Type"] = type;
                if (length > 0)
                {
                    settings[$"{c}:Fields:{i}:Length"] = length.ToString(CultureInfo.InvariantCulture);
                }
            }
        }

        return settings;
    }

    /// <summary>
    /// Simulates a wrong HP offset: memory reports <paramref name="hp"/> instead of the world's HP (null restores it).
    /// The values stay plausible, so only a comparison with another source (the screen) can notice.
    /// </summary>
    public void SimulateWrongHpOffset(int? hp)
    {
        lock (_sync)
        {
            _wrongHp = hp;
        }

        Publish();
    }

    /// <summary>Simulates a game update that breaks the player pointer: every player field becomes unreadable.</summary>
    public void BreakPlayerPointer()
    {
        lock (_sync)
        {
            _playerPointerBroken = true;
            Write<long>(0x000, 0);
        }
    }

    public void RestorePlayerPointer()
    {
        lock (_sync)
        {
            _playerPointerBroken = false;
            Write<long>(0x000, (long)(_base + PlayerOffset));
        }
    }

    public void Dispose()
    {
        _world.Changed -= Publish;
        lock (_sync)
        {
            if (_base is not null)
            {
                NativeMemory.Free(_base);
                _base = null;
            }
        }
    }

    /// <summary>Writes the world's current state into the image.</summary>
    private void Publish()
    {
        var world = _world.Snapshot();
        lock (_sync)
        {
            if (_base is null)
            {
                return;
            }

            Write(PlayerOffset + 0x0, _wrongHp ?? world.Hp);
            Write(PlayerOffset + 0x4, ScriptedWorld.MaxHp);
            Write(PlayerOffset + 0x8, 100);
            Write(PlayerOffset + 0xC, 100);
            Write(PlayerOffset + 0x10, 30);
            Write(PlayerOffset + 0x14, ScriptedWorld.MapId);
            Write(PlayerOffset + 0x18, world.PlayerX);
            Write(PlayerOffset + 0x20, world.PlayerY);
            if (!_playerPointerBroken)
            {
                Write<long>(0x000, (long)(_base + PlayerOffset));
            }

            if (_includeMonsters)
            {
                PublishMonsters(world.Monsters);
            }
        }
    }

    private void PublishMonsters(IReadOnlyList<MonsterView> monsters)
    {
        // Free the slots of monsters that are gone: a single aligned store of null, like a game freeing an object.
        foreach (var gone in _slotOf.Where(kv => monsters.All(m => m.Id != kv.Key)).ToList())
        {
            Write<long>(TableOffset + (gone.Value * 8), 0);
            _slotOf.Remove(gone.Key);
        }

        foreach (var monster in monsters.Take(MonsterSlots))
        {
            var isNew = !_slotOf.TryGetValue(monster.Id, out var slot);
            if (isNew)
            {
                slot = Enumerable.Range(0, MonsterSlots).First(s => !_slotOf.ContainsValue(s));
                _slotOf[monster.Id] = slot;
            }

            var at = SlotsOffset + (slot * SlotSize);
            Write(at + 0x0, (uint)monster.Id);
            Write(at + 0x4, (int)Math.Round(monster.HpRatio * 1000));
            Write(at + 0x8, 1000);
            Write(at + 0xC, ScriptedWorld.MapId);
            Write(at + 0x10, monster.X);
            Write(at + 0x18, monster.Y);
            WriteName(at + 0x20, monster.Name);
            if (isNew)
            {
                Write<long>(TableOffset + (slot * 8), (long)(_base + at)); // Published only once the structure is complete.
            }
        }
    }

    private void WriteName(int offset, string name)
    {
        var bytes = new byte[MonsterNameLength * 2];
        Encoding.Unicode.GetBytes(name.AsSpan(0, Math.Min(name.Length, MonsterNameLength - 1)), bytes);
        bytes.CopyTo(new Span<byte>(_base + offset, bytes.Length));
    }

    private void Write<T>(int offset, T value)
        where T : unmanaged =>
        System.Runtime.CompilerServices.Unsafe.Write(_base + offset, value);
}
