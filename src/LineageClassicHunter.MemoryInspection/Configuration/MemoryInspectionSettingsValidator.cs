using System.Globalization;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.MemoryInspection.Reading;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection.Configuration;

/// <summary>Validates <see cref="MemoryInspectionSettings"/>, including every pointer path, offset and value rule.</summary>
public sealed class MemoryInspectionSettingsValidator : IValidateOptions<MemoryInspectionSettings>
{
    private const int AssumedMaxPointerSize = 8;

    public ValidateOptionsResult Validate(string? name, MemoryInspectionSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var section = MemoryInspectionSettings.SectionName;
        var failures = new List<string>();

        if (options.PollingIntervalMilliseconds is < MemoryInspectionSettings.MinPollingIntervalMilliseconds or > MemoryInspectionSettings.MaxPollingIntervalMilliseconds)
        {
            failures.Add($"{section}:{nameof(options.PollingIntervalMilliseconds)} must be between {MemoryInspectionSettings.MinPollingIntervalMilliseconds} and {MemoryInspectionSettings.MaxPollingIntervalMilliseconds}.");
        }

        if (options.OpenRetryIntervalSeconds is < 1 or > 300)
        {
            failures.Add($"{section}:{nameof(options.OpenRetryIntervalSeconds)} must be between 1 and 300.");
        }

        var fieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < options.Fields.Count; i++)
        {
            var field = options.Fields[i];
            var label = $"{section}:{nameof(options.Fields)}[{i}]";
            ValidateName(field.Name, label, fieldNames, failures);
            ValidatePath(field.Path, $"{label}.Path", required: true, failures);
            ValidateValue(field.Type, field.Length, field.Min, field.Max, label, failures);
        }

        var collectionNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < options.Collections.Count; i++)
        {
            ValidateCollection(options.Collections[i], $"{section}:{nameof(options.Collections)}[{i}]", collectionNames, failures);
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateCollection(MemoryCollectionDefinition collection, string label, HashSet<string> names, List<string> failures)
    {
        ValidateName(collection.Name, label, names, failures);
        ValidatePath(collection.BasePath, $"{label}.BasePath", required: true, failures);
        ValidatePath(collection.CountPath, $"{label}.CountPath", required: false, failures);

        if (!Enum.IsDefined(collection.Layout))
        {
            failures.Add($"{label}.Layout must be PointerArray or Inline.");
        }

        if (collection.CountType is not (MemoryValueType.Byte or MemoryValueType.Int16 or MemoryValueType.UInt16
            or MemoryValueType.Int32 or MemoryValueType.UInt32 or MemoryValueType.Int64 or MemoryValueType.UInt64))
        {
            failures.Add($"{label}.CountType must be an integer type.");
        }

        if (collection.MaxCount is < 1 or > MemoryCollectionDefinition.MaxMaxCount)
        {
            failures.Add($"{label}.MaxCount must be between 1 and {MemoryCollectionDefinition.MaxMaxCount}.");
        }

        if (collection.Stride is < 0 or > MemoryCollectionDefinition.MaxStride)
        {
            failures.Add($"{label}.Stride must be between 0 and {MemoryCollectionDefinition.MaxStride}.");
        }
        else if (collection.Layout == MemoryCollectionLayout.Inline && collection.Stride == 0)
        {
            failures.Add($"{label}.Stride (the structure size) is required for the Inline layout.");
        }

        if (collection.Fields.Count == 0)
        {
            failures.Add($"{label}.Fields must contain at least one field.");
        }

        var fieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var elementSize = 0;
        for (var j = 0; j < collection.Fields.Count; j++)
        {
            var field = collection.Fields[j];
            var fieldLabel = $"{label}.Fields[{j}]";
            ValidateName(field.Name, fieldLabel, fieldNames, failures);
            ValidateValue(field.Type, field.Length, field.Min, field.Max, fieldLabel, failures);

            if (!HexOffset.TryParse(field.Offset, out var offset))
            {
                failures.Add($"{fieldLabel}.Offset '{field.Offset}' must be a hexadecimal offset between 0 and FFFF.");
            }
            else if (Enum.IsDefined(field.Type) && field.Length is >= 0 and <= MemoryInspectionSettings.MaxFieldLength)
            {
                elementSize = Math.Max(elementSize, offset + MemoryValueCodec.GetSize(field.Type, AssumedMaxPointerSize, field.Length));
            }
        }

        if (collection.Layout == MemoryCollectionLayout.Inline && collection.Stride > 0 && elementSize > collection.Stride)
        {
            failures.Add(string.Create(CultureInfo.InvariantCulture, $"{label}: fields extend to byte {elementSize}, beyond the Inline Stride {collection.Stride}."));
        }
    }

    private static void ValidateName(string name, string label, HashSet<string> names, List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            failures.Add($"{label}.Name must not be empty.");
        }
        else if (!names.Add(name))
        {
            failures.Add($"{label}.Name '{name}' is duplicated.");
        }
    }

    private static void ValidatePath(string? path, string label, bool required, List<string> failures)
    {
        if (!required && string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!PointerPath.TryParse(path, out _, out var error))
        {
            failures.Add($"{label}: {error}");
        }
    }

    private static void ValidateValue(MemoryValueType type, int length, double? min, double? max, string label, List<string> failures)
    {
        if (!Enum.IsDefined(type))
        {
            failures.Add($"{label}.Type is not a valid memory value type.");
            return;
        }

        var needsLength = type is MemoryValueType.Utf8String or MemoryValueType.Utf16String or MemoryValueType.Bytes;
        if (needsLength && length is < 1 or > MemoryInspectionSettings.MaxFieldLength)
        {
            failures.Add($"{label}.Length must be between 1 and {MemoryInspectionSettings.MaxFieldLength} for {type}.");
        }

        if (!MemoryValueCodec.IsNumeric(type) && (min is not null || max is not null))
        {
            failures.Add($"{label}: Min/Max apply only to numeric types.");
        }

        if (min is { } lower && max is { } upper && lower > upper)
        {
            failures.Add($"{label}: Min must not exceed Max.");
        }
    }
}
