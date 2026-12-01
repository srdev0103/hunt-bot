using LineageClassicHunter.Abstractions.Monitoring;
using Serilog;
using Serilog.Core;

namespace LineageClassicHunter.Infrastructure.Logging.Tests;

public sealed class InMemoryActivitySinkTests
{
    private static Logger CreateLogger(InMemoryActivitySink sink) =>
        new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_RejectsNonPositiveCapacity(int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryActivitySink(capacity));
    }

    [Fact]
    public void Emit_RendersMessageWithoutQuotingStrings_AndShortensSourceContext()
    {
        var sink = new InMemoryActivitySink(10);
        using var logger = CreateLogger(sink);

        logger.ForContext(Constants.SourceContextPropertyName, "LineageClassicHunter.Core.Application.ApplicationManager")
            .Information("Module {ModuleName} initialized", "Core");

        var entry = Assert.Single(sink.GetRecent());
        Assert.Equal("Module Core initialized", entry.Message);
        Assert.Equal("ApplicationManager", entry.Source);
        Assert.Equal(ActivityLevel.Information, entry.Level);
    }

    [Fact]
    public void Emit_WithoutSourceContext_UsesDefaultSource()
    {
        var sink = new InMemoryActivitySink(10);
        using var logger = CreateLogger(sink);

        logger.Warning("No context");

        Assert.Equal("Application", Assert.Single(sink.GetRecent()).Source);
    }

    [Fact]
    public void Emit_WithException_AppendsExceptionSummary()
    {
        var sink = new InMemoryActivitySink(10);
        using var logger = CreateLogger(sink);

        logger.Error(new InvalidOperationException("bad state"), "Operation failed");

        var entry = Assert.Single(sink.GetRecent());
        Assert.Equal(ActivityLevel.Error, entry.Level);
        Assert.Equal("Operation failed (InvalidOperationException: bad state)", entry.Message);
    }

    [Fact]
    public void Emit_BeyondCapacity_KeepsMostRecentEntriesOldestFirst()
    {
        var sink = new InMemoryActivitySink(3);
        using var logger = CreateLogger(sink);

        for (var i = 1; i <= 5; i++)
        {
            logger.Information("Entry {Index}", i);
        }

        Assert.Equal(["Entry 3", "Entry 4", "Entry 5"], sink.GetRecent().Select(e => e.Message));
    }

    [Fact]
    public void Emit_RaisesEntryAdded()
    {
        var sink = new InMemoryActivitySink(10);
        using var logger = CreateLogger(sink);
        ActivityEntry? raised = null;
        sink.EntryAdded += (_, e) => raised = e;

        logger.Information("Hello");

        Assert.NotNull(raised);
        Assert.Same(Assert.Single(sink.GetRecent()), raised);
    }

    [Theory]
    [InlineData(Serilog.Events.LogEventLevel.Verbose, ActivityLevel.Verbose)]
    [InlineData(Serilog.Events.LogEventLevel.Debug, ActivityLevel.Debug)]
    [InlineData(Serilog.Events.LogEventLevel.Information, ActivityLevel.Information)]
    [InlineData(Serilog.Events.LogEventLevel.Warning, ActivityLevel.Warning)]
    [InlineData(Serilog.Events.LogEventLevel.Error, ActivityLevel.Error)]
    [InlineData(Serilog.Events.LogEventLevel.Fatal, ActivityLevel.Fatal)]
    public void MapLevel_MapsEverySerilogLevel(Serilog.Events.LogEventLevel input, ActivityLevel expected)
    {
        Assert.Equal(expected, InMemoryActivitySink.MapLevel(input));
    }

    [Fact]
    public async Task Emit_FromManyThreads_RespectsCapacityWithoutErrors()
    {
        const int capacity = 50;
        var sink = new InMemoryActivitySink(capacity);
        using var logger = CreateLogger(sink);
        var raisedCount = 0;
        sink.EntryAdded += (_, _) => Interlocked.Increment(ref raisedCount);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(
            () =>
            {
                for (var i = 0; i < 500; i++)
                {
                    logger.Information("Thread {Thread} entry {Index}", t, i);
                    _ = sink.GetRecent();
                }
            },
            TestContext.Current.CancellationToken)));

        Assert.Equal(capacity, sink.GetRecent().Count);
        Assert.Equal(8 * 500, raisedCount);
    }
}
