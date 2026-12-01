using System.Globalization;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.MemoryInspection;

namespace LineageClassicHunter.GameStateProvider.Providers;

/// <summary>
/// Memory-based provider: maps Memory Inspection fields named by <see cref="GameStateFieldNames"/>
/// (for example <c>Player.Hp</c>) onto <see cref="PlayerState"/>. Only fields that passed memory validation are used;
/// configured-but-invalid fields are reported as warnings.
/// </summary>
internal sealed class MemoryDataProvider : IMemoryDataProvider
{
    public const int DefaultPriority = 200;

    private readonly IMemoryInspector _memoryInspector;

    public MemoryDataProvider(IMemoryInspector memoryInspector)
    {
        ArgumentNullException.ThrowIfNull(memoryInspector);
        _memoryInspector = memoryInspector;
    }

    public string Name => "Memory Inspection";

    public GameDataSourceKind Kind => GameDataSourceKind.Memory;

    public int Priority => DefaultPriority;

    public GameStateContribution Collect()
    {
        var snapshot = _memoryInspector.Current;
        if (snapshot.Status != MemoryInspectionStatus.Attached)
        {
            IReadOnlyList<StateValidationIssue> issues = snapshot.Status is MemoryInspectionStatus.AccessDenied or MemoryInspectionStatus.Unsupported or MemoryInspectionStatus.Error
                ? [new StateValidationIssue(ValidationSeverity.Warning, "Memory", $"Memory inspection {snapshot.Status}: {snapshot.Detail}")]
                : [];
            return GameStateContribution.Unavailable(Name, Kind, snapshot.Detail ?? $"Memory inspection: {snapshot.Status}.", issues);
        }

        var warnings = new List<StateValidationIssue>();

        MemoryFieldReading? Field(string name)
        {
            var reading = snapshot.Find(name);
            if (reading is null)
            {
                return null; // Not configured: simply not supplied.
            }

            if (!reading.IsValid)
            {
                warnings.Add(new StateValidationIssue(ValidationSeverity.Warning, name, $"Memory field is {reading.Status}: {reading.Detail}"));
                return null;
            }

            return reading;
        }

        int? Integer(string name) => Field(name)?.NumericValue is { } v ? ToInt32(v, name) : null;

        double? Number(string name) => Field(name)?.NumericValue;

        int? ToInt32(double value, string name)
        {
            if (value is >= int.MinValue and <= int.MaxValue && double.IsFinite(value))
            {
                return (int)Math.Round(value);
            }

            warnings.Add(new StateValidationIssue(ValidationSeverity.Warning, name, string.Create(CultureInfo.InvariantCulture, $"Value {value} does not fit a 32-bit integer.")));
            return null;
        }

        var x = Number(GameStateFieldNames.PlayerX);
        var y = Number(GameStateFieldNames.PlayerY);
        var mapId = Integer(GameStateFieldNames.PlayerMapId);

        var player = new PlayerState
        {
            Name = Field(GameStateFieldNames.PlayerName)?.Value as string,
            Level = Integer(GameStateFieldNames.PlayerLevel),
            Hp = Integer(GameStateFieldNames.PlayerHp),
            MaxHp = Integer(GameStateFieldNames.PlayerMaxHp),
            Mp = Integer(GameStateFieldNames.PlayerMp),
            MaxMp = Integer(GameStateFieldNames.PlayerMaxMp),
            Position = x is { } px && y is { } py ? new WorldPosition(px, py, mapId) : null,
        };

        var monsters = MapMonsters(snapshot.FindCollection(GameStateFieldNames.MonstersCollection), warnings);
        return new GameStateContribution(Name, Kind, true, null, player, monsters, warnings, null);
    }

    /// <summary>
    /// Maps the Monsters collection. Returns null (not supplied) when the collection is absent or unreadable,
    /// so a lower-priority provider can still supply monsters.
    /// </summary>
    private static List<MonsterState>? MapMonsters(MemoryCollectionReading? collection, List<StateValidationIssue> warnings)
    {
        if (collection is null)
        {
            return null;
        }

        if (!collection.IsValid)
        {
            warnings.Add(new StateValidationIssue(ValidationSeverity.Warning, GameStateFieldNames.MonstersCollection, $"Memory collection is {collection.Status}: {collection.Detail}"));
            return null;
        }

        var monsters = new List<MonsterState>(collection.Items.Count);
        var rejected = 0;
        foreach (var item in collection.Items)
        {
            double? Number(string name) => item.Find(name) is { IsValid: true, NumericValue: { } v } ? v : null;

            if (Number(MonsterFieldNames.X) is not { } x || Number(MonsterFieldNames.Y) is not { } y)
            {
                rejected++;
                continue;
            }

            var id = Number(MonsterFieldNames.Id) is { } rawId && rawId is >= long.MinValue and <= long.MaxValue
                ? (long)rawId
                : unchecked((long)item.Address);
            var mapId = Number(MonsterFieldNames.MapId) is { } map && map is >= int.MinValue and <= int.MaxValue ? (int?)map : null;

            double? hpRatio = Number(MonsterFieldNames.HpPercent) is { } percent
                ? percent / 100
                : Number(MonsterFieldNames.Hp) is { } hp && Number(MonsterFieldNames.MaxHp) is { } maxHp && maxHp > 0
                    ? hp / maxHp
                    : null;

            monsters.Add(new MonsterState(
                id,
                item.Find(MonsterFieldNames.Name) is { IsValid: true, Value: string name } ? name : null,
                new WorldPosition(x, y, mapId),
                hpRatio,
                IsAlive: hpRatio is null or > 0));
        }

        if (rejected > 0)
        {
            warnings.Add(new StateValidationIssue(
                ValidationSeverity.Warning,
                GameStateFieldNames.MonstersCollection,
                string.Create(CultureInfo.InvariantCulture, $"{rejected} monster entr{(rejected == 1 ? "y" : "ies")} skipped: X/Y missing or invalid.")));
        }

        return monsters;
    }
}
