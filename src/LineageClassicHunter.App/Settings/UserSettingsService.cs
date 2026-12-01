using System.IO;
using LineageClassicHunter.App.Composition;
using Microsoft.Extensions.Configuration;

namespace LineageClassicHunter.App.Settings;

/// <summary>Where the shipped defaults and the user's overrides live.</summary>
/// <param name="DefaultsDirectory">Folder containing <c>appsettings.json</c> (the application folder).</param>
/// <param name="UserSettingsPath">The user's override file, layered on top of the defaults.</param>
public sealed record SettingsFileLocations(string DefaultsDirectory, string UserSettingsPath)
{
    public const string UserSettingsFileName = "usersettings.json";

    public string DefaultsPath => Path.Combine(DefaultsDirectory, CompositionRoot.SettingsFileName);

    /// <summary>The application folder and <c>%LOCALAPPDATA%\LineageClassicHunter\usersettings.json</c>.</summary>
    public static SettingsFileLocations ForApplication() => new(
        AppContext.BaseDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LineageClassicHunter", UserSettingsFileName));
}

/// <summary>Reads and writes the settings the Settings panel manages.</summary>
public interface ISettingsService
{
    string UserSettingsPath { get; }

    /// <summary>The shipped defaults only (<c>appsettings.json</c>).</summary>
    /// <exception cref="InvalidDataException">A settings file is not valid JSON.</exception>
    IConfiguration LoadDefaults();

    /// <summary>Defaults plus the saved overrides: what the next start will use.</summary>
    /// <exception cref="InvalidDataException">A settings file is not valid JSON.</exception>
    IConfiguration LoadEffective();

    /// <summary>
    /// Validates and saves. Values equal to the default are not stored (so later edits of <c>appsettings.json</c>
    /// still apply). Each <paramref name="collections"/> entry replaces every saved item under its key.
    /// </summary>
    /// <param name="scalars">Flat key → value (<c>Decision:AttackRange</c> → <c>1</c>).</param>
    /// <param name="collections">List or dictionary key → its items (index or name → value).</param>
    /// <returns>Validation or I/O errors; empty when saved.</returns>
    IReadOnlyList<string> Save(
        IReadOnlyDictionary<string, string?> scalars,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> collections);

    /// <summary>Stores one override without full validation (used for the theme toggle).</summary>
    void SetValue(string key, string value);
}

/// <summary>Default <see cref="ISettingsService"/>: a JSON override file validated by the application's own validators.</summary>
public sealed class UserSettingsService : ISettingsService
{
    private readonly SettingsFileLocations _files;
    private readonly Lock _sync = new();

    public UserSettingsService(SettingsFileLocations files)
    {
        ArgumentNullException.ThrowIfNull(files);
        _files = files;
    }

    public string UserSettingsPath => _files.UserSettingsPath;

    public IConfiguration LoadDefaults() => Build(FlatSettingsJson.Read(_files.DefaultsPath));

    public IConfiguration LoadEffective() =>
        Build(FlatSettingsJson.Read(_files.DefaultsPath), FlatSettingsJson.Read(_files.UserSettingsPath));

    public IReadOnlyList<string> Save(
        IReadOnlyDictionary<string, string?> scalars,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> collections)
    {
        ArgumentNullException.ThrowIfNull(scalars);
        ArgumentNullException.ThrowIfNull(collections);

        lock (_sync)
        {
            Dictionary<string, string?> defaults;
            Dictionary<string, string?> overrides;
            try
            {
                defaults = FlatSettingsJson.Read(_files.DefaultsPath);
                overrides = FlatSettingsJson.Read(_files.UserSettingsPath);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return [ex.Message];
            }

            var errors = new List<string>();
            foreach (var (key, value) in scalars)
            {
                overrides.Remove(key);
                if (!string.Equals(value ?? string.Empty, defaults.GetValueOrDefault(key) ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    overrides[key] = value ?? string.Empty;
                }
            }

            foreach (var (key, items) in collections)
            {
                ReplaceCollection(key, items, defaults, overrides, errors);
            }

            if (errors.Count == 0)
            {
                errors.AddRange(CompositionRoot.ValidateSettings(Build(defaults, overrides)));
            }

            if (errors.Count > 0)
            {
                return errors;
            }

            try
            {
                FlatSettingsJson.Write(_files.UserSettingsPath, overrides);
                return [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [$"Could not write '{_files.UserSettingsPath}': {ex.Message}"];
            }
        }
    }

    public void SetValue(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        lock (_sync)
        {
            var defaults = FlatSettingsJson.Read(_files.DefaultsPath);
            var overrides = FlatSettingsJson.Read(_files.UserSettingsPath);
            if (string.Equals(value, defaults.GetValueOrDefault(key) ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                overrides.Remove(key);
            }
            else
            {
                overrides[key] = value;
            }

            FlatSettingsJson.Write(_files.UserSettingsPath, overrides);
        }
    }

    private static void ReplaceCollection(
        string key,
        IReadOnlyDictionary<string, string> items,
        Dictionary<string, string?> defaults,
        Dictionary<string, string?> overrides,
        List<string> errors)
    {
        var prefix = key + ConfigurationPath.KeyDelimiter;
        foreach (var saved in overrides.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            overrides.Remove(saved);
        }

        var defaultItems = defaults
            .Where(p => p.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && p.Value is not null)
            .ToDictionary(p => p.Key[prefix.Length..], p => p.Value!, StringComparer.OrdinalIgnoreCase);

        if (defaultItems.Count == items.Count
            && defaultItems.All(d => items.TryGetValue(d.Key, out var v) && string.Equals(v, d.Value, StringComparison.OrdinalIgnoreCase)))
        {
            return; // Same as the defaults: store nothing.
        }

        // Configuration layers merge item by item, so an override can change or add items but never remove one.
        var removed = defaultItems.Keys.Where(k => !items.ContainsKey(k)).ToList();
        if (removed.Count > 0)
        {
            errors.Add($"{key}: entries defined in appsettings.json cannot be removed here ({string.Join(", ", removed)}). Edit appsettings.json instead.");
            return;
        }

        foreach (var (itemKey, value) in items)
        {
            overrides[prefix + itemKey] = value;
        }
    }

    private static IConfiguration Build(params Dictionary<string, string?>[] layers)
    {
        var builder = new ConfigurationBuilder();
        foreach (var layer in layers)
        {
            builder.AddInMemoryCollection(layer);
        }

        return builder.Build();
    }
}
