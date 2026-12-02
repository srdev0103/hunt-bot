using LineageClassicHunter.Abstractions.Monitoring;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;

namespace LineageClassicHunter.Infrastructure.Logging.Tests;

/// <summary>Module 10 Error Logger: every warning and error, counted per level and source, with recent entries.</summary>
public sealed class ErrorCollectingSinkTests
{
    private static Logger CreateLogger(ErrorCollectingSink sink) =>
        new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();

    private static Serilog.ILogger From(Logger logger, string source) =>
        logger.ForContext(Constants.SourceContextPropertyName, $"LineageClassicHunter.Module.{source}");

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Constructor_RejectsNonPositiveCapacity(int capacity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ErrorCollectingSink(capacity));

    [Fact]
    public void CountsWarningsErrorsAndFatal_PerSource_AndIgnoresLowerLevels()
    {
        var sink = new ErrorCollectingSink(10);
        using var logger = CreateLogger(sink);

        From(logger, "GameStateManager").Warning("Provider {Name} failed", "Screen");
        From(logger, "GameStateManager").Error("Still failing");
        From(logger, "AutomationEngine").Fatal("Crashed");
        From(logger, "AutomationEngine").Information("Not an error");
        From(logger, "AutomationEngine").Debug("Not an error either");

        var snapshot = sink.Current;
        Assert.Equal((1, 1, 1, 3), (snapshot.Warnings, snapshot.Errors, snapshot.Fatal, snapshot.Total));
        Assert.Equal(2, snapshot.BySource["GameStateManager"]);
        Assert.Equal(1, snapshot.BySource["AutomationEngine"]);
        Assert.Equal(["Provider Screen failed", "Still failing", "Crashed"], snapshot.Recent.Select(e => e.Message));
        Assert.Equal([ActivityLevel.Warning, ActivityLevel.Error, ActivityLevel.Fatal], snapshot.Recent.Select(e => e.Level));
        Assert.NotNull(snapshot.FirstAt);
        Assert.True(snapshot.LastAt >= snapshot.FirstAt);
    }

    [Fact]
    public void KeepsTheExceptionTypeAndMessage_Separately()
    {
        var sink = new ErrorCollectingSink(10);
        using var logger = CreateLogger(sink);

        From(logger, "MemoryInspector").Error(new InvalidOperationException("read failed"), "Reading memory fields failed");

        var entry = Assert.Single(sink.Current.Recent);
        Assert.Equal("Reading memory fields failed", entry.Message);
        Assert.Equal((nameof(InvalidOperationException), "read failed"), (entry.ExceptionType, entry.ExceptionMessage));
        Assert.Equal("MemoryInspector", entry.Source);
    }

    [Fact]
    public void RecentEntriesAreBounded_ButCountsAreNot()
    {
        var sink = new ErrorCollectingSink(2);
        using var logger = CreateLogger(sink);

        for (var i = 1; i <= 5; i++)
        {
            logger.Warning("Warning {Number}", i);
        }

        Assert.Equal(5, sink.Current.Warnings);
        Assert.Equal(["Warning 4", "Warning 5"], sink.Current.Recent.Select(e => e.Message));
    }

    [Fact]
    public void Clear_ResetsEverything_AndRaisesChanged()
    {
        var sink = new ErrorCollectingSink(10);
        using var logger = CreateLogger(sink);
        var changed = 0;
        sink.Changed += (_, _) => changed++;

        logger.Error("Something failed");
        sink.Clear();

        Assert.Equal(2, changed);
        var snapshot = sink.Current;
        Assert.Equal(0, snapshot.Total);
        Assert.Empty(snapshot.BySource);
        Assert.Empty(snapshot.Recent);
        Assert.Null(snapshot.FirstAt);
        Assert.Null(snapshot.LastAt);
    }

    [Fact]
    public void ThroughTheApplicationPipeline_EveryWarningOfAnyComponentIsCollected()
    {
        using var directory = new TemporaryDirectory();
        using var provider = new ServiceCollection()
            .AddApplicationLogging(new ConfigurationBuilder().Build(), directory.Path)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        var errors = provider.GetRequiredService<IErrorLog>();
        var logger = provider.GetRequiredService<ILogger<ErrorCollectingSinkTests>>();

        logger.LogInformation("Fine");
        logger.LogWarning("Careful");
        logger.LogError(new TimeoutException("too slow"), "Failed");

        Assert.Same(provider.GetRequiredService<ErrorCollectingSink>(), errors);
        Assert.Equal((1, 1), (errors.Current.Warnings, errors.Current.Errors));
        Assert.Equal(2, errors.Current.BySource[nameof(ErrorCollectingSinkTests)]);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("10001")]
    public void InvalidErrorLogCapacity_IsRejected(string value)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new KeyValuePair<string, string?>("ApplicationLogging:ErrorLogCapacity", value)])
            .Build();

        var error = Assert.Throws<InvalidOperationException>(() => LoggingSettings.Load(configuration));
        Assert.Contains("ErrorLogCapacity", error.Message, StringComparison.Ordinal);
    }
}
