using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace LineageClassicHunter.Abstractions.MemoryInspection;

/// <summary>Value types supported by the value scanner.</summary>
public enum ScanValueType
{
    Byte = 0,
    Int16,
    Int32,
    Int64,
    Float,
    Double,
}

/// <summary>
/// A value to scan for. Integers are kept exact (a <see cref="double"/> cannot represent every 64-bit integer,
/// e.g. large IDs); fractional values are kept as <see cref="double"/>.
/// </summary>
public readonly record struct ScanValue
{
    private ScanValue(long? integer, double number)
    {
        Integer = integer;
        Number = number;
    }

    /// <summary>Exact integer value, when the value is integral.</summary>
    public long? Integer { get; }

    /// <summary>The value as a double (approximate for very large integers).</summary>
    public double Number { get; }

    public static ScanValue FromInt64(long value) => new(value, value);

    public static ScanValue FromDouble(double value) =>
        value == Math.Floor(value) && value is >= long.MinValue and < long.MaxValue
            ? new ScanValue((long)value, value)
            : new ScanValue(null, value);

    public static implicit operator ScanValue(int value) => FromInt64(value);

    public static implicit operator ScanValue(long value) => FromInt64(value);

    public static implicit operator ScanValue(double value) => FromDouble(value);

    /// <summary>Parses an integer (exactly) or a decimal number (invariant culture).</summary>
    public static bool TryParse(string? text, out ScanValue value)
    {
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
        {
            value = FromInt64(integer);
            return true;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
        {
            value = FromDouble(number);
            return true;
        }

        value = default;
        return false;
    }

    public override string ToString() =>
        Integer?.ToString(CultureInfo.InvariantCulture) ?? Number.ToString(CultureInfo.InvariantCulture);
}

/// <summary>How a next scan filters previous results.</summary>
public enum ScanComparison
{
    /// <summary>Current value equals the given value (floats: within tolerance).</summary>
    Equal = 0,
    NotEqual,
    GreaterThan,
    LessThan,

    /// <summary>Value differs from the previous scan.</summary>
    Changed,

    /// <summary>Value is identical to the previous scan.</summary>
    Unchanged,
    Increased,
    Decreased,
}

/// <summary>Options controlling which memory is scanned and how.</summary>
public sealed class MemoryScanOptions
{
    /// <summary>Only test addresses aligned to the value size (much faster; game data is normally aligned).</summary>
    public bool Aligned { get; init; } = true;

    public bool IncludePrivate { get; init; } = true;

    public bool IncludeImage { get; init; } = true;

    public bool IncludeMapped { get; init; }

    /// <summary>Only scan writable memory (live game values are writable; code and constants are not).</summary>
    public bool WritableOnly { get; init; } = true;

    /// <summary>Maximum stored results. When exceeded, the result is marked truncated.</summary>
    public int MaxResults { get; init; } = 2_000_000;

    /// <summary>Equality tolerance for Float/Double comparisons.</summary>
    public double FloatTolerance { get; init; } = 0.0001;

    public ulong? StartAddress { get; init; }

    public ulong? EndAddress { get; init; }
}

/// <summary>Result of a value scan: candidate addresses and the raw value each held at scan time.</summary>
public sealed class MemoryScanResult
{
    public required ScanValueType ValueType { get; init; }

    /// <summary>Candidate addresses, ascending.</summary>
    public required IReadOnlyList<ulong> Addresses { get; init; }

    /// <summary>Raw little-endian bits of each candidate's value at scan time (parallel to <see cref="Addresses"/>).</summary>
    public required IReadOnlyList<ulong> RawValues { get; init; }

    /// <summary>True when <see cref="MemoryScanOptions.MaxResults"/> stopped the scan early.</summary>
    public bool IsTruncated { get; init; }

    public int RegionsScanned { get; init; }

    public ulong BytesScanned { get; init; }

    public TimeSpan Elapsed { get; init; }

    public int Count => Addresses.Count;
}

/// <summary>
/// A byte signature with wildcards, e.g. <c>"48 8B 05 ?? ?? ?? ?? 48 85 C0"</c>.
/// Signatures locate code or data that moves between game updates.
/// </summary>
public sealed class BytePattern
{
    private BytePattern(byte[] bytes, bool[] mask)
    {
        Bytes = bytes;
        Mask = mask;
    }

    /// <summary>Pattern bytes (wildcard positions hold 0).</summary>
    public IReadOnlyList<byte> Bytes { get; }

    /// <summary><c>true</c> where the byte must match; <c>false</c> for wildcards.</summary>
    public IReadOnlyList<bool> Mask { get; }

    public int Length => Bytes.Count;

    public bool Matches(ReadOnlySpan<byte> data)
    {
        if (data.Length < Length)
        {
            return false;
        }

        for (var i = 0; i < Length; i++)
        {
            if (Mask[i] && data[i] != Bytes[i])
            {
                return false;
            }
        }

        return true;
    }

    public override string ToString() =>
        string.Join(' ', Bytes.Select((b, i) => Mask[i] ? b.ToString("X2", CultureInfo.InvariantCulture) : "??"));

    /// <exception cref="FormatException">The text is not a valid pattern.</exception>
    public static BytePattern Parse(string text) =>
        TryParse(text, out var pattern, out var error) ? pattern : throw new FormatException(error);

    public static bool TryParse(string? text, [NotNullWhen(true)] out BytePattern? pattern, out string error)
    {
        pattern = null;
        var tokens = (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            error = "Pattern is empty.";
            return false;
        }

        var bytes = new byte[tokens.Length];
        var mask = new bool[tokens.Length];
        for (var i = 0; i < tokens.Length; i++)
        {
            if (tokens[i] is "?" or "??")
            {
                continue;
            }

            if (tokens[i].Length != 2 || !byte.TryParse(tokens[i], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[i]))
            {
                error = $"Invalid pattern token '{tokens[i]}' (use two hex digits or ??).";
                return false;
            }

            mask[i] = true;
        }

        if (!mask.Any(m => m))
        {
            error = "Pattern must contain at least one concrete byte.";
            return false;
        }

        pattern = new BytePattern(bytes, mask);
        error = string.Empty;
        return true;
    }
}

/// <summary>An address that holds a pointer into the vicinity of a target address.</summary>
/// <param name="Address">Where the pointer is stored.</param>
/// <param name="PointerValue">The pointer value.</param>
/// <param name="Offset">Target minus pointer value (the field offset inside the pointed-to structure).</param>
/// <param name="ModuleName">Module containing <paramref name="Address"/>, if any (a "static" pointer).</param>
/// <param name="ModuleOffset">Offset of <paramref name="Address"/> inside that module.</param>
public sealed record PointerCandidate(ulong Address, ulong PointerValue, long Offset, string? ModuleName, ulong? ModuleOffset)
{
    /// <summary>Static pointers live in a module image and survive restarts; they make good chain bases.</summary>
    public bool IsStatic => ModuleName is not null;
}

/// <summary>Memory analytics: value scanning, signature scanning and pointer discovery.</summary>
public interface IMemoryScanner
{
    /// <summary>Scans memory for values equal to <paramref name="value"/>.</summary>
    MemoryScanResult FirstScan(IProcessMemory memory, ScanValueType type, ScanValue value, MemoryScanOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-reads the previous candidates and keeps those matching <paramref name="comparison"/>.
    /// <paramref name="value"/> is required for Equal, NotEqual, GreaterThan and LessThan.
    /// </summary>
    MemoryScanResult NextScan(IProcessMemory memory, MemoryScanResult previous, ScanComparison comparison, ScanValue? value = null, MemoryScanOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Finds a byte signature, inside one module or (when <paramref name="moduleName"/> is null) in regions selected by <paramref name="options"/>.</summary>
    IReadOnlyList<ulong> FindPattern(IProcessMemory memory, BytePattern pattern, string? moduleName = null, MemoryScanOptions? options = null, int maxResults = 100, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds stored pointers whose value lies in <c>[target - maxOffset, target]</c>, i.e. pointers to a
    /// structure that contains <paramref name="targetAddress"/>. Static (module) pointers are listed first.
    /// </summary>
    IReadOnlyList<PointerCandidate> FindPointersTo(IProcessMemory memory, ulong targetAddress, int maxOffset = 0x1000, bool staticOnly = false, int maxResults = 1000, CancellationToken cancellationToken = default);
}
