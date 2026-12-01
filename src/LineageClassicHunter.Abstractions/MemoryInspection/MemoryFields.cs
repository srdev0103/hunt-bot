using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.Abstractions.MemoryInspection;

/// <summary>Type of a configured memory field.</summary>
public enum MemoryValueType
{
    Byte = 0,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Int64,
    UInt64,
    Float,
    Double,

    /// <summary>A pointer of the target's width (4 or 8 bytes).</summary>
    Pointer,

    /// <summary>Fixed-length UTF-8/ANSI buffer, cut at the first NUL.</summary>
    Utf8String,

    /// <summary>Fixed-length UTF-16 buffer (Length = characters), cut at the first NUL.</summary>
    Utf16String,

    /// <summary>Raw bytes, reported as a hex string.</summary>
    Bytes,
}

/// <summary>Validation outcome of one field reading.</summary>
public enum MemoryFieldStatus
{
    Valid = 0,

    /// <summary>Read successfully but outside the configured Min/Max: the layout is probably wrong or stale.</summary>
    OutOfRange,

    /// <summary>The pointer path could not be followed (unknown module, null or unreadable pointer).</summary>
    Unresolved,

    /// <summary>The final address could not be read.</summary>
    ReadFailed,
}

/// <summary>One configured field read from memory.</summary>
/// <param name="Name">Field name from configuration (for example <c>Player.Hp</c>).</param>
/// <param name="Type">Field type.</param>
/// <param name="Address">Resolved address, when resolution succeeded.</param>
/// <param name="Value">Decoded value: a boxed numeric type matching <paramref name="Type"/>, <see cref="ulong"/> for
/// pointers, or <see cref="string"/> for strings and bytes (hex). Null when not read.</param>
/// <param name="Status">Validation status.</param>
/// <param name="Detail">Explanation for non-valid statuses.</param>
public sealed record MemoryFieldReading(string Name, MemoryValueType Type, ulong? Address, object? Value, MemoryFieldStatus Status, string? Detail)
{
    public bool IsValid => Status == MemoryFieldStatus.Valid;

    /// <summary>Numeric value as <see cref="double"/>, or null for non-numeric fields.</summary>
    public double? NumericValue => Value switch
    {
        byte v => v,
        short v => v,
        ushort v => v,
        int v => v,
        uint v => v,
        long v => v,
        ulong v => v,
        float v => v,
        double v => v,
        _ => null,
    };
}

/// <summary>One element of a memory collection (for example one monster object).</summary>
/// <param name="Index">Position in the table.</param>
/// <param name="Address">Address of the element's structure.</param>
/// <param name="Fields">Decoded and validated fields of the element.</param>
public sealed record MemoryCollectionItem(int Index, ulong Address, IReadOnlyList<MemoryFieldReading> Fields)
{
    public MemoryFieldReading? Find(string name) =>
        Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    public bool Equals(MemoryCollectionItem? other) =>
        other is not null && Index == other.Index && Address == other.Address && Fields.SequenceEqual(other.Fields);

    public override int GetHashCode() => HashCode.Combine(Index, Address, Fields.Count);
}

/// <summary>
/// A table of structures read from memory (for example the monster list): a base address, an element count,
/// and per-element fields at fixed offsets.
/// </summary>
/// <param name="Name">Collection name from configuration (e.g. <c>Monsters</c>).</param>
/// <param name="Status"><see cref="MemoryFieldStatus.Valid"/> when the table itself was read; per-item problems are in the fields.</param>
/// <param name="BaseAddress">Resolved table address.</param>
/// <param name="DeclaredCount">Element count read from memory (or the configured maximum when there is no count).</param>
/// <param name="Items">Elements that could be read (null entries are not included).</param>
/// <param name="SkippedCount">Elements whose structure could not be read.</param>
/// <param name="Detail">Explanation for problems or truncation.</param>
public sealed record MemoryCollectionReading(
    string Name,
    MemoryFieldStatus Status,
    ulong? BaseAddress,
    int DeclaredCount,
    IReadOnlyList<MemoryCollectionItem> Items,
    int SkippedCount,
    string? Detail)
{
    public bool IsValid => Status == MemoryFieldStatus.Valid;

    public bool Equals(MemoryCollectionReading? other) =>
        other is not null && Name == other.Name && Status == other.Status && BaseAddress == other.BaseAddress
        && DeclaredCount == other.DeclaredCount && SkippedCount == other.SkippedCount && Detail == other.Detail
        && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Name, Status, BaseAddress, DeclaredCount, Items.Count);
}

/// <summary>Reads and validates the configured memory fields and collections from a memory session.</summary>
public interface IMemoryDataReader
{
    /// <summary>Names of the configured fields, in configuration order.</summary>
    IReadOnlyList<string> FieldNames { get; }

    /// <summary>Names of the configured collections, in configuration order.</summary>
    IReadOnlyList<string> CollectionNames { get; }

    IReadOnlyList<MemoryFieldReading> ReadFields(IProcessMemory memory);

    IReadOnlyList<MemoryCollectionReading> ReadCollections(IProcessMemory memory);
}

/// <summary>Status of live memory inspection of the game process.</summary>
public enum MemoryInspectionStatus
{
    Unknown = 0,

    /// <summary>Disabled in configuration.</summary>
    Disabled,

    /// <summary>No game process is selected.</summary>
    NoProcess,

    /// <summary>A read session is open and fields are being read.</summary>
    Attached,

    /// <summary>The OS denied read access. Reported, never circumvented.</summary>
    AccessDenied,

    /// <summary>The target cannot be inspected by this build.</summary>
    Unsupported,

    Error,
}

/// <summary>Latest memory inspection result.</summary>
public sealed record MemoryInspectionSnapshot(
    MemoryInspectionStatus Status,
    int? ProcessId,
    ProcessBitness Bitness,
    IReadOnlyList<MemoryFieldReading> Fields,
    string? Detail)
{
    public static MemoryInspectionSnapshot Initial { get; } = new(MemoryInspectionStatus.Unknown, null, ProcessBitness.Unknown, [], null);

    /// <summary>Configured collections (tables of structures), in configuration order.</summary>
    public IReadOnlyList<MemoryCollectionReading> Collections { get; init; } = [];

    public int ValidFieldCount => Fields.Count(f => f.IsValid);

    public MemoryFieldReading? Find(string name) =>
        Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    public MemoryCollectionReading? FindCollection(string name) =>
        Collections.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    public bool Equals(MemoryInspectionSnapshot? other) =>
        other is not null
        && Status == other.Status
        && ProcessId == other.ProcessId
        && Bitness == other.Bitness
        && Detail == other.Detail
        && Fields.SequenceEqual(other.Fields)
        && Collections.SequenceEqual(other.Collections);

    public override int GetHashCode() => HashCode.Combine(Status, ProcessId, Bitness, Detail, Fields.Count);
}

/// <summary>Raised when the <see cref="MemoryInspectionSnapshot"/> changes.</summary>
public sealed class MemoryInspectionChangedEventArgs(MemoryInspectionSnapshot previous, MemoryInspectionSnapshot current) : EventArgs
{
    public MemoryInspectionSnapshot Previous { get; } = previous;

    public MemoryInspectionSnapshot Current { get; } = current;
}
