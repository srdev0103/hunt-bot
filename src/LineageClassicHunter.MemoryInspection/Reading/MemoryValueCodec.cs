using System.Buffers.Binary;
using System.Text;
using LineageClassicHunter.Abstractions.MemoryInspection;

namespace LineageClassicHunter.MemoryInspection.Reading;

/// <summary>Sizes and decodes <see cref="MemoryValueType"/> values (little-endian, as on x86/x64).</summary>
internal static class MemoryValueCodec
{
    public static int GetSize(MemoryValueType type, int pointerSize, int length) => type switch
    {
        MemoryValueType.Byte => 1,
        MemoryValueType.Int16 or MemoryValueType.UInt16 => 2,
        MemoryValueType.Int32 or MemoryValueType.UInt32 or MemoryValueType.Float => 4,
        MemoryValueType.Int64 or MemoryValueType.UInt64 or MemoryValueType.Double => 8,
        MemoryValueType.Pointer => pointerSize,
        MemoryValueType.Utf8String or MemoryValueType.Bytes => length,
        MemoryValueType.Utf16String => length * 2,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown memory value type."),
    };

    public static object Decode(MemoryValueType type, ReadOnlySpan<byte> data, int pointerSize) => type switch
    {
        MemoryValueType.Byte => data[0],
        MemoryValueType.Int16 => BinaryPrimitives.ReadInt16LittleEndian(data),
        MemoryValueType.UInt16 => BinaryPrimitives.ReadUInt16LittleEndian(data),
        MemoryValueType.Int32 => BinaryPrimitives.ReadInt32LittleEndian(data),
        MemoryValueType.UInt32 => BinaryPrimitives.ReadUInt32LittleEndian(data),
        MemoryValueType.Int64 => BinaryPrimitives.ReadInt64LittleEndian(data),
        MemoryValueType.UInt64 => BinaryPrimitives.ReadUInt64LittleEndian(data),
        MemoryValueType.Float => BinaryPrimitives.ReadSingleLittleEndian(data),
        MemoryValueType.Double => BinaryPrimitives.ReadDoubleLittleEndian(data),
        MemoryValueType.Pointer => pointerSize == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt64LittleEndian(data),
        MemoryValueType.Utf8String => DecodeUtf8(data),
        MemoryValueType.Utf16String => DecodeUtf16(data),
        MemoryValueType.Bytes => Convert.ToHexString(data),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown memory value type."),
    };

    public static bool IsNumeric(MemoryValueType type) =>
        type is not (MemoryValueType.Pointer or MemoryValueType.Utf8String or MemoryValueType.Utf16String or MemoryValueType.Bytes);

    private static string DecodeUtf8(ReadOnlySpan<byte> data)
    {
        var end = data.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end >= 0 ? data[..end] : data);
    }

    private static string DecodeUtf16(ReadOnlySpan<byte> data)
    {
        var chars = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(data[..(data.Length & ~1)]);
        var end = chars.IndexOf('\0');
        return new string(end >= 0 ? chars[..end] : chars);
    }
}
