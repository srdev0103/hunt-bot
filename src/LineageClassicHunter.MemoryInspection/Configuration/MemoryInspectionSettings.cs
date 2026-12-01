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

    /// <summary>Tables of structures to read (for example the monster list).</summary>
    public List<MemoryCollectionDefinition> Collections { get; set; } = [];

    public TimeSpan PollingInterval => TimeSpan.FromMilliseconds(PollingIntervalMilliseconds);

    public TimeSpan OpenRetryInterval => TimeSpan.FromSeconds(OpenRetryIntervalSeconds);
}

/// <summary>How the elements of a collection are stored.</summary>
public enum MemoryCollectionLayout
{
    /// <summary>The table holds pointers to the element structures (the most common layout for game objects).</summary>
    PointerArray = 0,

    /// <summary>The table holds the element structures themselves, back to back.</summary>
    Inline,
}

/// <summary>
/// A table of structures, such as the monster list.
/// </summary>
/// <remarks>
/// <code>
/// PointerArray:  [BasePath] → ptr0, ptr1, ... (Stride apart)   each ptr → { field at Offset, ... }
/// Inline:        [BasePath] → struct0, struct1, ... (Stride apart) { field at Offset, ... }
/// </code>
/// </remarks>
public sealed class MemoryCollectionDefinition
{
    public const int MaxMaxCount = 10_000;
    public const int MaxStride = 65_536;

    /// <summary>Unique collection name, for example <c>Monsters</c>.</summary>
    public string Name { get; set; } = string.Empty;

    public MemoryCollectionLayout Layout { get; set; } = MemoryCollectionLayout.PointerArray;

    /// <summary>Pointer path to the first table entry.</summary>
    public string BasePath { get; set; } = string.Empty;

    /// <summary>Optional pointer path to the element count. Without it, <see cref="MaxCount"/> entries are read.</summary>
    public string? CountPath { get; set; }

    /// <summary>Integer type of the count value.</summary>
    public MemoryValueType CountType { get; set; } = MemoryValueType.Int32;

    /// <summary>Upper bound on elements read (protects against garbage counts).</summary>
    public int MaxCount { get; set; } = 256;

    /// <summary>
    /// Distance in bytes between table entries. PointerArray: 0 means the pointer size. Inline: the structure size (required).
    /// </summary>
    public int Stride { get; set; }

    /// <summary>PointerArray only: ignore null entries (free slots) instead of reporting them.</summary>
    public bool SkipNullEntries { get; set; } = true;

    /// <summary>Fields of each element.</summary>
    public List<MemoryCollectionFieldDefinition> Fields { get; set; } = [];
}

/// <summary>A field inside each element of a collection.</summary>
public sealed class MemoryCollectionFieldDefinition
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Hexadecimal offset from the start of the element, for example <c>"1C"</c> or <c>"0x1C"</c>.</summary>
    public string Offset { get; set; } = "0";

    public MemoryValueType Type { get; set; } = MemoryValueType.Int32;

    public int Length { get; set; }

    public double? Min { get; set; }

    public double? Max { get; set; }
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
