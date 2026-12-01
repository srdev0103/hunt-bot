using System.IO;
using LineageClassicHunter.App.Settings;

namespace LineageClassicHunter.App.Tests.Settings;

public sealed class FlatSettingsJsonTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "LineageClassicHunter.Tests", Guid.NewGuid().ToString("N"), "s.json");

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(_file)!, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    [Fact]
    public void WriteThenRead_RoundTripsEveryValueExactly()
    {
        var values = new Dictionary<string, string?>
        {
            ["Decision:AttackRange"] = "1.5",
            ["Decision:TargetPriorities:Orc"] = "2",
            ["Automation:Enabled"] = "false",
            ["Automation:Keys:Heal"] = "01",        // Looks numeric but must stay the string "01".
            ["Automation:Keys:Rest"] = string.Empty,
            ["WindowsIntegration:GameProcessNames:0"] = "lineage",
            ["WindowsIntegration:GameProcessNames:1"] = "lin2",
            ["Application:Title"] = "Hunter \"quoted\"",
        };

        FlatSettingsJson.Write(_file, values);
        var read = FlatSettingsJson.Read(_file);

        // Booleans are written as JSON literals, which configuration reads back as "False"/"True": equal for binding.
        Assert.Equal(values.Keys.Order(StringComparer.OrdinalIgnoreCase), read.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.All(values, p => Assert.Equal(p.Value, read[p.Key], ignoreCase: true));
        Assert.Equal("01", read["Automation:Keys:Heal"]);
        Assert.False(File.Exists(_file + ".tmp"));
    }

    [Fact]
    public void ToJson_UsesArraysForIndexedKeys_AndLiteralsForNumbersAndBooleans()
    {
        var json = FlatSettingsJson.ToJson(new Dictionary<string, string?>
        {
            ["A:List:0"] = "x",
            ["A:List:1"] = "y",
            ["A:Map:0x"] = "z",
            ["A:Number"] = "5",
            ["A:Flag"] = "true",
            ["A:Text"] = "01",
        });

        Assert.Contains("\"List\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"0x\": \"z\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Number\": 5", json, StringComparison.Ordinal);
        Assert.Contains("\"Flag\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"Text\": \"01\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_MissingFile_IsEmpty()
    {
        Assert.Empty(FlatSettingsJson.Read(_file));
    }
}
