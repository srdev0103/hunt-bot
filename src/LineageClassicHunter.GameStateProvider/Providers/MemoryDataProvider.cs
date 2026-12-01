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

        return new GameStateContribution(Name, Kind, true, null, player, null, warnings, null);
    }
}
