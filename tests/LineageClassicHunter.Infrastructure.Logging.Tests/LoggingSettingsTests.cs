using Microsoft.Extensions.Configuration;
using Serilog.Events;

namespace LineageClassicHunter.Infrastructure.Logging.Tests;

public sealed class LoggingSettingsTests
{
    private static IConfiguration Configuration(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    [Fact]
    public void Load_WithoutSection_ReturnsValidDefaults()
    {
        var settings = LoggingSettings.Load(Configuration());

        Assert.Equal(LogEventLevel.Information, settings.MinimumLevel);
        Assert.Equal(200, settings.ActivityFeedCapacity);
        Assert.Empty(settings.Validate());
    }

    [Fact]
    public void Load_BindsConfiguredValues()
    {
        var settings = LoggingSettings.Load(Configuration(
            ("ApplicationLogging:MinimumLevel", "Debug"),
            ("ApplicationLogging:ActivityFeedCapacity", "50"),
            ("ApplicationLogging:RetainedFileCountLimit", "3")));

        Assert.Equal(LogEventLevel.Debug, settings.MinimumLevel);
        Assert.Equal(50, settings.ActivityFeedCapacity);
        Assert.Equal(3, settings.RetainedFileCountLimit);
    }

    [Theory]
    [InlineData("ApplicationLogging:ActivityFeedCapacity", "0")]
    [InlineData("ApplicationLogging:RetainedFileCountLimit", "0")]
    [InlineData("ApplicationLogging:FileSizeLimitBytes", "10")]
    public void Load_InvalidValues_Throws(string key, string value)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => LoggingSettings.Load(Configuration((key, value))));

        Assert.Contains(key.Split(':')[1], ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveLogDirectory_DefaultsToLocalAppData()
    {
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LineageClassicHunter", "logs");

        Assert.Equal(expected, new LoggingSettings().ResolveLogDirectory());
    }

    [Fact]
    public void ResolveLogDirectory_ExpandsEnvironmentVariables()
    {
        var settings = new LoggingSettings { LogDirectory = "%TEMP%\\hunter-logs" };

        Assert.Equal(Environment.ExpandEnvironmentVariables("%TEMP%\\hunter-logs"), settings.ResolveLogDirectory());
        Assert.DoesNotContain("%", settings.ResolveLogDirectory(), StringComparison.Ordinal);
    }
}
