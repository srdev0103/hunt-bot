using LineageClassicHunter.Abstractions.MemoryInspection;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection.Configuration;

/// <summary>Validates <see cref="MemoryInspectionSettings"/>, including every field's pointer path.</summary>
public sealed class MemoryInspectionSettingsValidator : IValidateOptions<MemoryInspectionSettings>
{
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

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < options.Fields.Count; i++)
        {
            var field = options.Fields[i];
            var label = $"{section}:{nameof(options.Fields)}[{i}]";

            if (string.IsNullOrWhiteSpace(field.Name))
            {
                failures.Add($"{label}.Name must not be empty.");
            }
            else if (!names.Add(field.Name))
            {
                failures.Add($"{label}.Name '{field.Name}' is duplicated.");
            }

            if (!PointerPath.TryParse(field.Path, out _, out var pathError))
            {
                failures.Add($"{label}.Path: {pathError}");
            }

            if (!Enum.IsDefined(field.Type))
            {
                failures.Add($"{label}.Type is not a valid memory value type.");
            }

            var needsLength = field.Type is MemoryValueType.Utf8String or MemoryValueType.Utf16String or MemoryValueType.Bytes;
            if (needsLength && field.Length is < 1 or > MemoryInspectionSettings.MaxFieldLength)
            {
                failures.Add($"{label}.Length must be between 1 and {MemoryInspectionSettings.MaxFieldLength} for {field.Type}.");
            }

            var isNumeric = !needsLength && field.Type != MemoryValueType.Pointer;
            if (!isNumeric && (field.Min is not null || field.Max is not null))
            {
                failures.Add($"{label}: Min/Max apply only to numeric types.");
            }

            if (field.Min is { } min && field.Max is { } max && min > max)
            {
                failures.Add($"{label}: Min must not exceed Max.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
