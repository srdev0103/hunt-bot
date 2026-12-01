using System.Buffers.Binary;
using System.Globalization;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.MemoryInspection.Configuration;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection.Reading;

/// <summary>
/// Default <see cref="IMemoryDataReader"/>. Fields: resolve the pointer path, read, decode, validate.
/// Collections: resolve the table, read the count, read the whole table in one call, then read each element's
/// structure in one call and decode its fields.
/// </summary>
internal sealed class MemoryDataReader : IMemoryDataReader
{
    private const int StackBufferLimit = 256;

    private readonly IReadOnlyList<CompiledField> _fields;
    private readonly IReadOnlyList<CompiledCollection> _collections;

    public MemoryDataReader(IOptions<MemoryInspectionSettings> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Paths and offsets were validated by MemoryInspectionSettingsValidator; Parse throws only on programming errors.
        _fields = [.. settings.Value.Fields.Select(f => new CompiledField(f.Name, PointerPath.Parse(f.Path), f.Type, f.Length, f.Min, f.Max))];
        _collections = [.. settings.Value.Collections.Select(Compile)];
        FieldNames = [.. _fields.Select(f => f.Name)];
        CollectionNames = [.. _collections.Select(c => c.Name)];
    }

    public IReadOnlyList<string> FieldNames { get; }

    public IReadOnlyList<string> CollectionNames { get; }

    public IReadOnlyList<MemoryFieldReading> ReadFields(IProcessMemory memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        return [.. _fields.Select(f => ReadField(memory, f))];
    }

    public IReadOnlyList<MemoryCollectionReading> ReadCollections(IProcessMemory memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        return [.. _collections.Select(c => ReadCollection(memory, c))];
    }

    internal static MemoryFieldReading ReadField(IProcessMemory memory, CompiledField field)
    {
        var resolution = memory.Resolve(field.Path);
        if (!resolution.Succeeded)
        {
            return new MemoryFieldReading(field.Name, field.Type, null, null, MemoryFieldStatus.Unresolved, resolution.Error);
        }

        var size = MemoryValueCodec.GetSize(field.Type, memory.PointerSize, field.Length);
        Span<byte> buffer = size <= StackBufferLimit ? stackalloc byte[size] : new byte[size];
        var status = memory.Read(resolution.Address, buffer, out var bytesRead);
        if (status != MemoryReadStatus.Success || bytesRead != size)
        {
            return new MemoryFieldReading(
                field.Name, field.Type, resolution.Address, null, MemoryFieldStatus.ReadFailed,
                Format($"Read of {size} byte(s) at 0x{resolution.Address:X} failed: {status}."));
        }

        return Decode(field.Name, field.Type, resolution.Address, buffer, memory.PointerSize, field.Min, field.Max);
    }

    internal static MemoryCollectionReading ReadCollection(IProcessMemory memory, CompiledCollection collection)
    {
        MemoryCollectionReading Failed(MemoryFieldStatus status, ulong? baseAddress, string detail) =>
            new(collection.Name, status, baseAddress, 0, [], 0, detail);

        var table = memory.Resolve(collection.BasePath);
        if (!table.Succeeded)
        {
            return Failed(MemoryFieldStatus.Unresolved, null, $"Table: {table.Error}");
        }

        var notes = new List<string>();
        var count = collection.MaxCount;
        if (collection.CountPath is not null)
        {
            var countField = ReadField(memory, new CompiledField("Count", collection.CountPath, collection.CountType, 0, null, null));
            if (countField.NumericValue is not { } declared)
            {
                return Failed(countField.Status, table.Address, $"Count: {countField.Detail}");
            }

            if (declared < 0)
            {
                return Failed(MemoryFieldStatus.OutOfRange, table.Address, Format($"Count {declared} is negative."));
            }

            if (declared > collection.MaxCount)
            {
                notes.Add(Format($"Count {declared} exceeds MaxCount {collection.MaxCount}; truncated."));
            }

            count = (int)Math.Min(declared, collection.MaxCount);
        }

        var pointerSize = memory.PointerSize;
        var stride = collection.Stride > 0 ? collection.Stride : pointerSize;
        var tableBytes = new byte[count * stride];
        memory.Read(table.Address, tableBytes, out var tableRead);
        var readableEntries = Math.Max(tableRead, 0) / stride;
        if (readableEntries == 0 && count > 0)
        {
            return Failed(MemoryFieldStatus.ReadFailed, table.Address, Format($"Table at 0x{table.Address:X} is unreadable."));
        }

        if (readableEntries < count)
        {
            notes.Add(Format($"Only {readableEntries} of {count} table entries were readable."));
        }

        var items = new List<MemoryCollectionItem>();
        var skipped = 0;
        var elementSize = collection.Fields.Max(f => f.Offset + MemoryValueCodec.GetSize(f.Type, pointerSize, f.Length));
        var element = new byte[elementSize];
        for (var index = 0; index < readableEntries; index++)
        {
            var entry = tableBytes.AsSpan(index * stride, stride);
            ulong address;
            ReadOnlySpan<byte> data;

            if (collection.Layout == MemoryCollectionLayout.Inline)
            {
                address = table.Address + (ulong)(index * stride);
                data = entry[..elementSize];
            }
            else
            {
                address = pointerSize == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(entry) : BinaryPrimitives.ReadUInt64LittleEndian(entry);
                if (address == 0)
                {
                    if (!collection.SkipNullEntries)
                    {
                        skipped++;
                    }

                    continue;
                }

                if (memory.Read(address, element, out var elementRead) != MemoryReadStatus.Success || elementRead != element.Length)
                {
                    skipped++;
                    continue;
                }

                data = element;
            }

            var fields = new MemoryFieldReading[collection.Fields.Count];
            for (var f = 0; f < fields.Length; f++)
            {
                var field = collection.Fields[f];
                var size = MemoryValueCodec.GetSize(field.Type, pointerSize, field.Length);
                fields[f] = Decode(field.Name, field.Type, address + (ulong)field.Offset, data.Slice(field.Offset, size), pointerSize, field.Min, field.Max);
            }

            items.Add(new MemoryCollectionItem(index, address, fields));
        }

        if (skipped > 0)
        {
            notes.Add(Format($"{skipped} element(s) could not be read."));
        }

        return new MemoryCollectionReading(
            collection.Name, MemoryFieldStatus.Valid, table.Address, count, items, skipped, notes.Count == 0 ? null : string.Join(' ', notes));
    }

    /// <summary>Decodes a value and applies range validation.</summary>
    internal static MemoryFieldReading Decode(string name, MemoryValueType type, ulong address, ReadOnlySpan<byte> data, int pointerSize, double? min, double? max)
    {
        var value = MemoryValueCodec.Decode(type, data, pointerSize);
        var reading = new MemoryFieldReading(name, type, address, value, MemoryFieldStatus.Valid, null);
        if (reading.NumericValue is not { } number)
        {
            return reading;
        }

        if (double.IsNaN(number) || double.IsInfinity(number))
        {
            return reading with { Status = MemoryFieldStatus.OutOfRange, Detail = "Value is not a finite number." };
        }

        if ((min is { } lower && number < lower) || (max is { } upper && number > upper))
        {
            return reading with
            {
                Status = MemoryFieldStatus.OutOfRange,
                Detail = Format($"Value {number} is outside [{min?.ToString(CultureInfo.InvariantCulture) ?? "-∞"}, {max?.ToString(CultureInfo.InvariantCulture) ?? "∞"}]."),
            };
        }

        return reading;
    }

    private static CompiledCollection Compile(MemoryCollectionDefinition definition)
    {
        var fields = definition.Fields
            .Select(f => new CompiledCollectionField(f.Name, HexOffset.Parse(f.Offset), f.Type, f.Length, f.Min, f.Max))
            .ToArray();

        return new CompiledCollection(
            definition.Name,
            definition.Layout,
            PointerPath.Parse(definition.BasePath),
            string.IsNullOrWhiteSpace(definition.CountPath) ? null : PointerPath.Parse(definition.CountPath),
            definition.CountType,
            definition.MaxCount,
            definition.Stride,
            definition.SkipNullEntries,
            fields);
    }

    private static string Format(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    internal sealed record CompiledField(string Name, PointerPath Path, MemoryValueType Type, int Length, double? Min, double? Max);

    internal sealed record CompiledCollectionField(string Name, int Offset, MemoryValueType Type, int Length, double? Min, double? Max);

    internal sealed record CompiledCollection(
        string Name,
        MemoryCollectionLayout Layout,
        PointerPath BasePath,
        PointerPath? CountPath,
        MemoryValueType CountType,
        int MaxCount,
        int Stride,
        bool SkipNullEntries,
        IReadOnlyList<CompiledCollectionField> Fields);
}
