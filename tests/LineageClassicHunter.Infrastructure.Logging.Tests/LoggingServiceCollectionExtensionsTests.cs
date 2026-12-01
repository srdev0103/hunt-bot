using LineageClassicHunter.Abstractions.Monitoring;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LineageClassicHunter.Infrastructure.Logging.Tests;

public sealed class LoggingServiceCollectionExtensionsTests
{
    [Fact]
    public void AddApplicationLogging_WritesToFileAndActivityFeed_AndFlushesOnDispose()
    {
        using var directory = new TemporaryDirectory();
        var configuration = new ConfigurationBuilder().Build();
        IActivityFeed feed;

        using (var provider = new ServiceCollection()
                   .AddApplicationLogging(configuration, directory.Path)
                   .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }))
        {
            feed = provider.GetRequiredService<IActivityFeed>();
            var logger = provider.GetRequiredService<ILogger<LoggingServiceCollectionExtensionsTests>>();

            logger.LogInformation("Integration message {Value}", 42);
            logger.LogDebug("Below minimum level");

            Assert.Same(provider.GetRequiredService<InMemoryActivitySink>(), feed);
        }

        var entry = Assert.Single(feed.GetRecent());
        Assert.Equal("Integration message 42", entry.Message);
        Assert.Equal(nameof(LoggingServiceCollectionExtensionsTests), entry.Source);

        var logFile = Assert.Single(Directory.GetFiles(directory.Path, "hunter-*.log"));
        var content = File.ReadAllText(logFile);
        Assert.Contains("Integration message 42", content, StringComparison.Ordinal);
        Assert.Contains("[INF]", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Below minimum level", content, StringComparison.Ordinal);
    }

    [Fact]
    public void AddApplicationLogging_InvalidConfiguration_Throws()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new KeyValuePair<string, string?>("ApplicationLogging:ActivityFeedCapacity", "0")])
            .Build();

        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddApplicationLogging(configuration, Path.GetTempPath()));
    }
}
