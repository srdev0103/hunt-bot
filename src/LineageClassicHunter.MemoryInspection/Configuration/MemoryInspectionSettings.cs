using LineageClassicHunter.Abstractions.MemoryInspection;

namespace LineageClassicHunter.MemoryInspection.Configuration;

/// <summary>Settings bound from the <c>MemoryInspection</c> configuration section.</summary>
public sealed class MemoryInspectionSettings
{
    public const string SectionName = "MemoryInspection";

    public const int MinPollingIntervalMilliseconds = 50;
    public const int MaxPollingIntervalMilliseconds = 10_000;
    public const int MaxFieldLength = 4096;

    /// <summary>When false, live inspection is off (analytics tools still work).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How often configured fields are read.</summary>
    public int PollingIntervalMilliseconds { get; set; } = 250;

    /// <summary>After a failed attach (e.g. access denied), wait this long before retrying for the same process.</summary>
    public int OpenRetryIntervalSeconds { get; set; } = 5;

    /// <summary>The memory layout: fields to read, each located by a pointer path.</summary>
    public List<MemoryFieldDefinition> Fields { get; set; } = [];

    public TimeSpan PollingInterval => TimeSpan.FromMilliseconds(PollingIntervalMilliseconds);

    public TimeSpan OpenRetryInterval => TimeSpan.FromSeconds(OpenRetryIntervalSeconds);
}

/// <summary>One field of the memory layout.</summary>
public sealed class MemoryFieldDefinition
{
    /// <summary>Unique name, for example <c>Player.Hp</c>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Pointer path, for example <c>Game.exe+1A2B3C, 10, 4</c> (see <see cref="PointerPath"/>).</summary>
    public string Path { get; set; } = string.Empty;

    public MemoryValueType Type { get; set; } = MemoryValueType.Int32;

    /// <summary>Length for strings (characters) and Bytes (bytes). Ignored for other types.</summary>
    public int Length { get; set; }

    /// <summary>Optional inclusive lower bound for numeric validation.</summary>
    public double? Min { get; set; }

    /// <summary>Optional inclusive upper bound for numeric validation.</summary>
    public double? Max { get; set; }
}
