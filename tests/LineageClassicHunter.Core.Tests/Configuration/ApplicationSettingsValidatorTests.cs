using LineageClassicHunter.Core.Configuration;

namespace LineageClassicHunter.Core.Tests.Configuration;

public sealed class ApplicationSettingsValidatorTests
{
    private readonly ApplicationSettingsValidator _validator = new();

    [Fact]
    public void Defaults_AreValid()
    {
        Assert.True(_validator.Validate(null, new ApplicationSettings()).Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyTitle_Fails(string title)
    {
        var result = _validator.Validate(null, new ApplicationSettings { Title = title });

        Assert.True(result.Failed);
        Assert.Contains(nameof(ApplicationSettings.Title), result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(121)]
    public void ShutdownTimeoutOutOfRange_Fails(int seconds)
    {
        var result = _validator.Validate(null, new ApplicationSettings { ShutdownTimeoutSeconds = seconds });

        Assert.True(result.Failed);
        Assert.Contains(nameof(ApplicationSettings.ShutdownTimeoutSeconds), result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(120)]
    public void ShutdownTimeoutAtBounds_Succeeds(int seconds)
    {
        Assert.True(_validator.Validate(null, new ApplicationSettings { ShutdownTimeoutSeconds = seconds }).Succeeded);
    }
}
