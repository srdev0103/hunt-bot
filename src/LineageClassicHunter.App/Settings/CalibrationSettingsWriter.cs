using System.Globalization;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.Geometry;
using Microsoft.Extensions.Configuration;

namespace LineageClassicHunter.App.Settings;

/// <summary>
/// Writes what the calibration window produces into the user's settings: detection templates
/// (<c>Detection:Templates</c>) and status bars (<c>ScreenAnalysis:Bars</c>). Existing entries are kept; a bar for the same
/// field is replaced. Everything is validated by the application's own validators before it is saved.
/// </summary>
public sealed class CalibrationSettingsWriter(ISettingsService settings)
{
    public const string TemplatesKey = "Detection:Templates";
    public const string BarsKey = "ScreenAnalysis:Bars";

    /// <summary>Adds a detection template. Returns validation or I/O errors; empty when saved.</summary>
    public IReadOnlyList<string> AddTemplate(string label, string imagePath, double threshold = 0.85)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);

        var items = Items(TemplatesKey);
        var index = Count(items);
        items[$"{index}:Label"] = label.Trim();
        items[$"{index}:Path"] = imagePath;
        items[$"{index}:Threshold"] = threshold.ToString(CultureInfo.InvariantCulture);
        return Save(TemplatesKey, items);
    }

    /// <summary>
    /// Sets the bar for <paramref name="field"/> (<c>Player.Hp</c> or <c>Player.Mp</c>), replacing an existing bar for the
    /// same field. Returns validation or I/O errors; empty when saved.
    /// </summary>
    public IReadOnlyList<string> SetBar(string field, ScreenRectangle region, BarColourRange colour)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentNullException.ThrowIfNull(colour);

        var items = Items(BarsKey);
        var index = Enumerable.Range(0, Count(items))
            .Where(i => string.Equals(items.GetValueOrDefault($"{i}:Field"), field, StringComparison.OrdinalIgnoreCase))
            .DefaultIfEmpty(Count(items))
            .First();

        foreach (var key in items.Keys.Where(k => k.StartsWith($"{index}:", StringComparison.Ordinal)).ToList())
        {
            items.Remove(key);
        }

        string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
        items[$"{index}:Field"] = field;
        items[$"{index}:Region:X"] = Text(region.X);
        items[$"{index}:Region:Y"] = Text(region.Y);
        items[$"{index}:Region:Width"] = Text(region.Width);
        items[$"{index}:Region:Height"] = Text(region.Height);
        items[$"{index}:Direction"] = "LeftToRight";
        items[$"{index}:HueMin"] = Text(colour.HueMin);
        items[$"{index}:HueMax"] = Text(colour.HueMax);
        items[$"{index}:SaturationMin"] = Text(colour.SaturationMin);
        items[$"{index}:SaturationMax"] = Text(colour.SaturationMax);
        items[$"{index}:ValueMin"] = Text(colour.ValueMin);
        items[$"{index}:ValueMax"] = Text(colour.ValueMax);
        return Save(BarsKey, items);
    }

    /// <summary>The effective (defaults + saved) items of a list, as flat keys relative to it (<c>0:Label</c>).</summary>
    private Dictionary<string, string> Items(string key) =>
        settings.LoadEffective().GetSection(key).AsEnumerable(makePathsRelative: true)
            .Where(p => p.Value is not null)
            .ToDictionary(p => p.Key, p => p.Value!, StringComparer.OrdinalIgnoreCase);

    /// <summary>Number of list entries (the highest index + 1).</summary>
    private static int Count(Dictionary<string, string> items) =>
        items.Keys
            .Select(k => int.TryParse(k.Split(ConfigurationPath.KeyDelimiter)[0], NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i + 1 : 0)
            .DefaultIfEmpty(0)
            .Max();

    private IReadOnlyList<string> Save(string key, Dictionary<string, string> items) =>
        settings.Save(new Dictionary<string, string?>(), new Dictionary<string, IReadOnlyDictionary<string, string>> { [key] = items });
}
