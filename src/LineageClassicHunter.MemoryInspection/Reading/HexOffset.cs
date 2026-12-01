using System.Globalization;

namespace LineageClassicHunter.MemoryInspection.Reading;

/// <summary>Parses structure offsets written in hexadecimal (<c>1C</c> or <c>0x1C</c>), 0..FFFF.</summary>
internal static class HexOffset
{
    public const int Max = 0xFFFF;

    public static bool TryParse(string? text, out int offset)
    {
        offset = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var digits = text.Trim();
        digits = digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? digits[2..] : digits;
        return digits.Length > 0
            && int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out offset)
            && offset is >= 0 and <= Max;
    }

    public static int Parse(string text) =>
        TryParse(text, out var offset) ? offset : throw new FormatException($"'{text}' is not a hexadecimal offset.");
}
