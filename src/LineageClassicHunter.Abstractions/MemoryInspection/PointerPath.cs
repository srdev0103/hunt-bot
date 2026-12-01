using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace LineageClassicHunter.Abstractions.MemoryInspection;

/// <summary>
/// A multi-level pointer path: a static base address followed by dereference offsets.
/// </summary>
/// <remarks>
/// <para>Text format (all numbers hexadecimal, <c>0x</c> optional):</para>
/// <code>
/// Game.exe+1A2B3C, 10, 4     module-relative base, then two offsets
/// 7FF6A0001000               absolute address, no dereference
/// 7FF6A0001000, 0            absolute address, dereference once
/// Game.exe+100, -8           offsets may be negative
/// </code>
/// <para>Resolution: <c>address = module base + base offset</c>; then for each offset,
/// <c>address = ReadPointer(address) + offset</c>. The final address is the field's location.
/// This matches the convention used by common memory-analysis tools.</para>
/// </remarks>
public sealed record PointerPath(string? ModuleName, ulong BaseOffset, IReadOnlyList<long> Offsets)
{
    public bool Equals(PointerPath? other) =>
        other is not null
        && string.Equals(ModuleName, other.ModuleName, StringComparison.OrdinalIgnoreCase)
        && BaseOffset == other.BaseOffset
        && Offsets.SequenceEqual(other.Offsets);

    public override int GetHashCode() =>
        HashCode.Combine(ModuleName?.ToUpperInvariant(), BaseOffset, Offsets.Count);

    public override string ToString()
    {
        var head = ModuleName is null
            ? string.Create(CultureInfo.InvariantCulture, $"0x{BaseOffset:X}")
            : string.Create(CultureInfo.InvariantCulture, $"{ModuleName}+0x{BaseOffset:X}");
        return head + string.Concat(Offsets.Select(o => o < 0
            ? string.Create(CultureInfo.InvariantCulture, $", -0x{-o:X}")
            : string.Create(CultureInfo.InvariantCulture, $", 0x{o:X}")));
    }

    /// <exception cref="FormatException">The text is not a valid pointer path.</exception>
    public static PointerPath Parse(string text) =>
        TryParse(text, out var path, out var error) ? path : throw new FormatException(error);

    public static bool TryParse(string? text, [NotNullWhen(true)] out PointerPath? path, out string error)
    {
        path = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Pointer path is empty.";
            return false;
        }

        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Any(p => p.Length == 0))
        {
            error = $"Pointer path '{text}' contains an empty segment.";
            return false;
        }

        string? module = null;
        ulong baseOffset;
        var head = parts[0];
        var plus = head.LastIndexOf('+');
        if (plus >= 0)
        {
            module = head[..plus].Trim().Trim('"', '\'');
            if (module.Length == 0)
            {
                error = $"Pointer path '{text}' has an empty module name.";
                return false;
            }

            if (!TryParseHex(head[(plus + 1)..].Trim(), out baseOffset))
            {
                error = $"Pointer path '{text}' has an invalid base offset.";
                return false;
            }
        }
        else if (!TryParseHex(head, out baseOffset))
        {
            error = $"Pointer path '{text}' has an invalid base address.";
            return false;
        }

        var offsets = new List<long>(parts.Length - 1);
        foreach (var part in parts.Skip(1))
        {
            var negative = part.StartsWith('-');
            if (!TryParseHex(negative ? part[1..].Trim() : part, out var magnitude) || magnitude > long.MaxValue)
            {
                error = $"Pointer path '{text}' has an invalid offset '{part}'.";
                return false;
            }

            offsets.Add(negative ? -(long)magnitude : (long)magnitude);
        }

        path = new PointerPath(module, baseOffset, offsets);
        error = string.Empty;
        return true;
    }

    private static bool TryParseHex(string text, out ulong value)
    {
        var digits = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
        return ulong.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value) && digits.Length > 0;
    }
}
