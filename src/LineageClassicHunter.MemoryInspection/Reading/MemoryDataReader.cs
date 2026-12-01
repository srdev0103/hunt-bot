using System.Globalization;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.MemoryInspection.Configuration;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection.Reading;

/// <summary>
/// Default <see cref="IMemoryDataReader"/>: resolves each configured field's pointer path, reads and decodes
/// the value, and validates it against the configured range.
/// </summary>
internal sealed class MemoryDataReader : IMemoryDataReader
{
    private const int StackBufferLimit = 256;

    private readonly IReadOnlyList<CompiledField> _fields;

    public MemoryDataReader(IOptions<MemoryInspectionSettings> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Paths were validated by MemoryInspectionSettingsValidator; Parse throws only on programming errors.
        _fields = [.. settings.Value.Fields.Select(f => new CompiledField(f.Name, PointerPath.Parse(f.Path), f.Type, f.Length, f.Min, f.Max))];
        FieldNames = [.. _fields.Select(f => f.Name)];
    }

    public IReadOnlyList<string> FieldNames { get; }

    public IReadOnlyList<MemoryFieldReading> ReadFields(IProcessMemory memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        return [.. _fields.Select(f => ReadField(memory, f))];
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
                string.Create(CultureInfo.InvariantCulture, $"Read of {size} byte(s) at 0x{resolution.Address:X} failed: {status}."));
        }

        var value = MemoryValueCodec.Decode(field.Type, buffer, memory.PointerSize);
        var reading = new MemoryFieldReading(field.Name, field.Type, resolution.Address, value, MemoryFieldStatus.Valid, null);
        return Validate(reading, field);
    }

    private static MemoryFieldReading Validate(MemoryFieldReading reading, CompiledField field)
    {
        if (reading.NumericValue is not { } number)
        {
            return reading;
        }

        if (double.IsNaN(number) || double.IsInfinity(number))
        {
            return reading with { Status = MemoryFieldStatus.OutOfRange, Detail = "Value is not a finite number." };
        }

        if ((field.Min is { } min && number < min) || (field.Max is { } max && number > max))
        {
            return reading with
            {
                Status = MemoryFieldStatus.OutOfRange,
                Detail = string.Create(CultureInfo.InvariantCulture, $"Value {number} is outside [{field.Min?.ToString(CultureInfo.InvariantCulture) ?? "-∞"}, {field.Max?.ToString(CultureInfo.InvariantCulture) ?? "∞"}]."),
            };
        }

        return reading;
    }

    internal sealed record CompiledField(string Name, PointerPath Path, MemoryValueType Type, int Length, double? Min, double? Max);
}
