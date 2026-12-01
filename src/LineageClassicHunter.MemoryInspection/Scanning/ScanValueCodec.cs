using System.Buffers.Binary;
using LineageClassicHunter.Abstractions.MemoryInspection;

namespace LineageClassicHunter.MemoryInspection.Scanning;

/// <summary>Raw-bit handling and comparison logic for <see cref="ScanValueType"/>.</summary>
/// <remarks>
/// Integer types are compared as <see cref="long"/> (exact); floating-point types as <see cref="double"/>
/// with a tolerance for equality.
/// </remarks>
internal static class ScanValueCodec
{
    public static int GetSize(ScanValueType type) => type switch
    {
        ScanValueType.Byte => 1,
        ScanValueType.Int16 => 2,
        ScanValueType.Int32 or ScanValueType.Float => 4,
        ScanValueType.Int64 or ScanValueType.Double => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown scan value type."),
    };

    public static bool IsFloatingPoint(ScanValueType type) => type is ScanValueType.Float or ScanValueType.Double;

    public static ulong ReadRaw(ReadOnlySpan<byte> data, int size) => size switch
    {
        1 => data[0],
        2 => BinaryPrimitives.ReadUInt16LittleEndian(data),
        4 => BinaryPrimitives.ReadUInt32LittleEndian(data),
        8 => BinaryPrimitives.ReadUInt64LittleEndian(data),
        _ => throw new ArgumentOutOfRangeException(nameof(size), size, "Unsupported value size."),
    };

    /// <summary>Signed integer interpretation (Byte is unsigned 0–255).</summary>
    public static long ToInt64(ScanValueType type, ulong raw) => type switch
    {
        ScanValueType.Byte => (byte)raw,
        ScanValueType.Int16 => (short)raw,
        ScanValueType.Int32 => (int)raw,
        ScanValueType.Int64 => (long)raw,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not an integer type."),
    };

    public static double ToDouble(ScanValueType type, ulong raw) => type switch
    {
        ScanValueType.Float => BitConverter.Int32BitsToSingle((int)raw),
        ScanValueType.Double => BitConverter.Int64BitsToDouble((long)raw),
        _ => ToInt64(type, raw),
    };

    /// <summary>True when <paramref name="comparison"/> needs an explicit value.</summary>
    public static bool RequiresValue(ScanComparison comparison) =>
        comparison is ScanComparison.Equal or ScanComparison.NotEqual or ScanComparison.GreaterThan or ScanComparison.LessThan;

    public static bool Matches(ScanValueType type, ulong currentRaw, ScanComparison comparison, ScanValue target, ulong previousRaw, double tolerance)
    {
        // Changed/Unchanged compare raw bits, so they also work for NaN and exact identity.
        switch (comparison)
        {
            case ScanComparison.Changed:
                return currentRaw != previousRaw;
            case ScanComparison.Unchanged:
                return currentRaw == previousRaw;
        }

        return IsFloatingPoint(type)
            ? MatchesFloatingPoint(ToDouble(type, currentRaw), comparison, target.Number, ToDouble(type, previousRaw), tolerance)
            : MatchesInteger(ToInt64(type, currentRaw), comparison, target, ToInt64(type, previousRaw));
    }

    private static bool MatchesInteger(long current, ScanComparison comparison, ScanValue target, long previous)
    {
        // A fractional target (e.g. 10.5) can never equal an integer and compares by its double value.
        return comparison switch
        {
            ScanComparison.Equal => target.Integer == current,
            ScanComparison.NotEqual => target.Integer != current,
            ScanComparison.GreaterThan => target.Integer is { } i ? current > i : current > target.Number,
            ScanComparison.LessThan => target.Integer is { } j ? current < j : current < target.Number,
            ScanComparison.Increased => current > previous,
            ScanComparison.Decreased => current < previous,
            _ => false,
        };
    }

    private static bool MatchesFloatingPoint(double current, ScanComparison comparison, double target, double previous, double tolerance)
    {
        if (double.IsNaN(current))
        {
            return false;
        }

        return comparison switch
        {
            ScanComparison.Equal => Math.Abs(current - target) <= tolerance,
            ScanComparison.NotEqual => Math.Abs(current - target) > tolerance,
            ScanComparison.GreaterThan => current > target,
            ScanComparison.LessThan => current < target,
            ScanComparison.Increased => current > previous,
            ScanComparison.Decreased => current < previous,
            _ => false,
        };
    }
}
