using System.IO;
using LineageClassicHunter.App.Composition;
using LineageClassicHunter.App.Settings;

namespace LineageClassicHunter.App.Tests.Settings;

/// <summary>A temporary folder holding a copy of the shipped appsettings.json and a user settings path.</summary>
internal sealed class SettingsTestFolder : IDisposable
{
    public SettingsTestFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "LineageClassicHunter.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        File.Copy(Path.Combine(AppContext.BaseDirectory, CompositionRoot.SettingsFileName), Path.Combine(Root, CompositionRoot.SettingsFileName));
        Files = new SettingsFileLocations(Root, Path.Combine(Root, "user", SettingsFileLocations.UserSettingsFileName));
    }

    public string Root { get; }

    public SettingsFileLocations Files { get; }

    public string UserFile => Files.UserSettingsPath;

    public string ReadUserFile() => File.ReadAllText(UserFile);

    public Dictionary<string, string?> UserValues() => FlatSettingsJson.Read(UserFile);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }
}
