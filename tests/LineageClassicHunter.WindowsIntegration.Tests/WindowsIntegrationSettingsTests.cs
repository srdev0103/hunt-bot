using LineageClassicHunter.WindowsIntegration.Configuration;

namespace LineageClassicHunter.WindowsIntegration.Tests;

public sealed class WindowsIntegrationSettingsTests
{
    private readonly WindowsIntegrationSettingsValidator _validator = new();

    [Fact]
    public void Defaults_AreValid_AndNotConfigured()
    {
        var settings = new WindowsIntegrationSettings();

        Assert.True(_validator.Validate(null, settings).Succeeded);
        Assert.Empty(settings.GetNormalizedProcessNames());
        Assert.Equal(TimeSpan.FromSeconds(1), settings.PollingInterval);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(60_001)]
    public void PollingIntervalOutOfRange_Fails(int milliseconds)
    {
        var result = _validator.Validate(null, new WindowsIntegrationSettings { PollingIntervalMilliseconds = milliseconds });

        Assert.True(result.Failed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(@"C:\Games\Game.exe")]
    [InlineData("dir/Game")]
    public void InvalidProcessName_Fails(string processName)
    {
        var result = _validator.Validate(null, new WindowsIntegrationSettings { GameProcessNames = [processName] });

        Assert.True(result.Failed);
        Assert.Contains(nameof(WindowsIntegrationSettings.GameProcessNames), result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void NormalizedProcessNames_TrimStripExtensionAndDeduplicate()
    {
        var settings = new WindowsIntegrationSettings { GameProcessNames = [" Game.exe", "GAME", "Other.EXE", "Name.With.Dots"] };

        Assert.Equal(["Game", "Other", "Name.With.Dots"], settings.GetNormalizedProcessNames());
    }
}
