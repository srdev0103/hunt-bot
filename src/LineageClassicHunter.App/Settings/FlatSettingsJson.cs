using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;

namespace LineageClassicHunter.App.Settings;

/// <summary>
/// Converts between JSON settings files and flat configuration keys (<c>Section:Key</c>, <c>List:0</c>), using the
/// same rules as <see cref="Microsoft.Extensions.Configuration"/> so that what is written reads back unchanged
/// (booleans, written as JSON literals, read back capitalised: <c>false</c> → <c>"False"</c>).
/// </summary>
public static class FlatSettingsJson
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    /// <summary>Leaf values of a JSON file; an empty dictionary when the file does not exist.</summary>
    /// <exception cref="InvalidDataException">The file is not valid JSON.</exception>
    public static Dictionary<string, string?> Read(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var result = NewDictionary();
        if (!File.Exists(filePath))
        {
            return result;
        }

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(Path.GetFullPath(filePath), optional: true, reloadOnChange: false)
                .Build();
            foreach (var (key, value) in configuration.AsEnumerable())
            {
                if (value is not null)
                {
                    result[key] = value;
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"The settings file '{filePath}' is not valid JSON: {ex.Message}", ex);
        }

        return result;
    }

    /// <summary>Writes flat keys as nested JSON (atomically: a temporary file is moved over the target).</summary>
    public static void Write(string filePath, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(values);

        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = filePath + ".tmp";
        File.WriteAllText(temporary, ToJson(values));
        File.Move(temporary, filePath, overwrite: true);
    }

    /// <summary>Nested, indented JSON for flat keys. Objects whose keys are exactly 0..n-1 become arrays.</summary>
    public static string ToJson(IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var root = new JsonObject();
        foreach (var (key, value) in values.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var segments = key.Split(ConfigurationPath.KeyDelimiter);
            var node = root;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                if (node[segments[i]] is not JsonObject child)
                {
                    child = new JsonObject();
                    node[segments[i]] = child;
                }

                node = child;
            }

            node[segments[^1]] = ToValue(value);
        }

        return ConvertIndexedObjects(root).ToJsonString(WriteOptions);
    }

    public static Dictionary<string, string?> NewDictionary() => new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Booleans and numbers are written as JSON literals (numbers only when they read back identically).</summary>
    private static JsonNode? ToValue(string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (bool.TryParse(value, out var flag) && (value == "true" || value == "false"))
        {
            return JsonValue.Create(flag);
        }

        if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer)
            && integer.ToString(CultureInfo.InvariantCulture) == value)
        {
            return JsonValue.Create(integer);
        }

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var real)
            && double.IsFinite(real)
            && real.ToString(CultureInfo.InvariantCulture) == value)
        {
            return JsonValue.Create(real);
        }

        return JsonValue.Create(value);
    }

    private static JsonNode ConvertIndexedObjects(JsonNode node)
    {
        if (node is not JsonObject obj)
        {
            return node;
        }

        var children = obj.Select(p => (p.Key, Value: p.Value)).ToList();
        foreach (var (key, _) in children)
        {
            obj.Remove(key);
        }

        var converted = children.Select(c => (c.Key, Value: c.Value is null ? null : ConvertIndexedObjects(c.Value))).ToList();
        var isArray = converted.Count > 0
            && converted.Select(c => c.Key).Order(StringComparer.Ordinal).SequenceEqual(
                Enumerable.Range(0, converted.Count).Select(i => i.ToString(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal));
        if (isArray)
        {
            var array = new JsonArray();
            foreach (var (_, value) in converted.OrderBy(c => int.Parse(c.Key, CultureInfo.InvariantCulture)))
            {
                array.Add(value);
            }

            return array;
        }

        var result = new JsonObject();
        foreach (var (key, value) in converted)
        {
            result[key] = value;
        }

        return result;
    }
}
