using System.Globalization;

namespace LineageClassicHunter.Automation.Input;

/// <summary>Maps key names (F5, Q, 1, Space, NumPad1, …) to Win32 virtual-key codes.</summary>
internal static class VirtualKeys
{
    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Backspace"] = 0x08,
        ["Tab"] = 0x09,
        ["Enter"] = 0x0D,
        ["Escape"] = 0x1B,
        ["Esc"] = 0x1B,
        ["Space"] = 0x20,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["End"] = 0x23,
        ["Home"] = 0x24,
        ["Left"] = 0x25,
        ["Up"] = 0x26,
        ["Right"] = 0x27,
        ["Down"] = 0x28,
        ["Insert"] = 0x2D,
        ["Delete"] = 0x2E,
    };

    public static bool TryParse(string? name, out int virtualKey)
    {
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var text = name.Trim();
        if (Named.TryGetValue(text, out virtualKey))
        {
            return true;
        }

        if (text.Length == 1 && char.IsAsciiLetterOrDigit(text[0]))
        {
            virtualKey = char.ToUpperInvariant(text[0]); // 'A'..'Z' = 0x41.., '0'..'9' = 0x30..
            return true;
        }

        if (text.Length is 2 or 3 && (text[0] is 'F' or 'f') && int.TryParse(text[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var function) && function is >= 1 and <= 24)
        {
            virtualKey = 0x70 + function - 1;
            return true;
        }

        if (text.StartsWith("NumPad", StringComparison.OrdinalIgnoreCase) && text.Length == 7 && char.IsAsciiDigit(text[6]))
        {
            virtualKey = 0x60 + (text[6] - '0');
            return true;
        }

        return false;
    }

    /// <summary>Navigation keys are "extended" and need KEYEVENTF_EXTENDEDKEY when sent by scan code.</summary>
    public static bool IsExtended(int virtualKey) => virtualKey is (>= 0x21 and <= 0x28) or 0x2D or 0x2E;
}
