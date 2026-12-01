using System.IO;
using LineageClassicHunter.App.Settings;

namespace LineageClassicHunter.App.Tests.Settings;

public sealed class UserSettingsServiceTests : IDisposable
{
    private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> NoCollections = [];

    private readonly SettingsTestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private UserSettingsService Create() => new(_folder.Files);

    [Fact]
    public void Save_StoresOnlyValuesThatDifferFromTheDefaults()
    {
        var service = Create();

        var errors = service.Save(
            new Dictionary<string, string?>
            {
                ["Decision:AttackRange"] = "2",          // differs
                ["Decision:MaxTargetDistance"] = "12",   // same as appsettings.json
                ["Automation:Enabled"] = "true",         // same (JSON true reads as "True")
                ["Automation:Keys:Heal"] = "F5",         // differs
            },
            NoCollections);

        Assert.Empty(errors);
        var saved = _folder.UserValues();
        Assert.Equal(2, saved.Count);
        Assert.Equal("2", saved["Decision:AttackRange"]);
        Assert.Equal("F5", saved["Automation:Keys:Heal"]);
        Assert.Equal("2", service.LoadEffective()["Decision:AttackRange"]);
        Assert.Equal("1", service.LoadDefaults()["Decision:AttackRange"]);
    }

    [Fact]
    public void Save_BackToTheDefault_RemovesTheOverride_AndKeepsUnrelatedOnes()
    {
        var service = Create();
        Assert.Empty(service.Save(new Dictionary<string, string?> { ["Decision:AttackRange"] = "3", ["Application:Title"] = "Mine" }, NoCollections));

        Assert.Empty(service.Save(new Dictionary<string, string?> { ["Decision:AttackRange"] = "1" }, NoCollections));

        var saved = _folder.UserValues();
        Assert.False(saved.ContainsKey("Decision:AttackRange"));
        Assert.Equal("Mine", saved["Application:Title"]); // Not managed by this save: preserved.
    }

    [Fact]
    public void Save_InvalidValues_AreRejectedWithMessages_AndNothingIsWritten()
    {
        var service = Create();

        var errors = service.Save(
            new Dictionary<string, string?> { ["Decision:AttackRange"] = "far", ["Automation:Keys:Heal"] = "NotAKey" },
            NoCollections);

        Assert.NotEmpty(errors);
        Assert.Contains(errors, e => e.Contains("AttackRange", StringComparison.Ordinal));
        Assert.False(File.Exists(_folder.UserFile));
    }

    [Fact]
    public void Save_Collections_ReplaceEarlierItems_AndAreWrittenAsJsonArrays()
    {
        var service = Create();
        Assert.Empty(service.Save(new Dictionary<string, string?>(), new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["WindowsIntegration:GameProcessNames"] = new Dictionary<string, string> { ["0"] = "lineage", ["1"] = "lin2" },
            ["Decision:TargetPriorities"] = new Dictionary<string, string> { ["Orc"] = "2", ["Imp"] = "1" },
        }));

        Assert.Empty(service.Save(new Dictionary<string, string?>(), new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["WindowsIntegration:GameProcessNames"] = new Dictionary<string, string> { ["0"] = "lineage" },
            ["Decision:TargetPriorities"] = new Dictionary<string, string> { ["Orc"] = "3" },
        }));

        var effective = service.LoadEffective();
        Assert.Equal(["lineage"], effective.GetSection("WindowsIntegration:GameProcessNames").GetChildren().Select(c => c.Value));
        Assert.Equal("3", effective["Decision:TargetPriorities:Orc"]);
        Assert.Null(effective["Decision:TargetPriorities:Imp"]);
        Assert.Contains("\"GameProcessNames\": [", _folder.ReadUserFile(), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_CannotRemoveItemsThatAppSettingsDefines()
    {
        var appSettings = Path.Combine(_folder.Root, "appsettings.json");
        File.WriteAllText(appSettings, File.ReadAllText(appSettings).Replace("\"GameProcessNames\": []", "\"GameProcessNames\": [\"a\", \"b\"]", StringComparison.Ordinal));
        var service = Create();

        var errors = service.Save(new Dictionary<string, string?>(), new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["WindowsIntegration:GameProcessNames"] = new Dictionary<string, string> { ["0"] = "c" },
        });

        Assert.Contains(errors, e => e.Contains("cannot be removed", StringComparison.Ordinal));
        Assert.False(File.Exists(_folder.UserFile));
    }

    [Fact]
    public void SetValue_StoresOrRemovesASingleOverride()
    {
        var service = Create();

        service.SetValue("Ui:Theme", "Dark");
        Assert.Equal("Dark", _folder.UserValues()["Ui:Theme"]);

        service.SetValue("Ui:Theme", "system"); // Equal to the default (case-insensitively): the override is removed.
        Assert.False(_folder.UserValues().ContainsKey("Ui:Theme"));
    }

    [Fact]
    public void CorruptUserFile_IsReportedClearly()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_folder.UserFile)!);
        File.WriteAllText(_folder.UserFile, "{ not json");
        var service = Create();

        var error = Assert.Throws<InvalidDataException>(service.LoadEffective);
        Assert.Contains(_folder.UserFile, error.Message, StringComparison.Ordinal);

        var saveErrors = service.Save(new Dictionary<string, string?> { ["Decision:AttackRange"] = "2" }, NoCollections);
        Assert.Contains(saveErrors, e => e.Contains("not valid JSON", StringComparison.Ordinal));
    }
}
