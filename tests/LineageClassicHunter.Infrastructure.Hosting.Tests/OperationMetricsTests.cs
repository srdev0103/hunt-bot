using Microsoft.Extensions.Logging.Abstractions;

namespace LineageClassicHunter.Infrastructure.Hosting.Tests;

/// <summary>Timing counters for Module 10 performance monitoring.</summary>
public sealed class OperationMetricsTests
{
    /// <summary>A clock whose timestamps only move when told to.</summary>
    private sealed class SteppingClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    [Fact]
    public void Recorder_CountsRuns_FailuresAndOverruns_AndTracksLastAverageAndMax()
    {
        var clock = new SteppingClock();
        var recorder = new OperationRecorder(clock);
        Assert.Equal(OperationMetrics.Empty, recorder.Snapshot());

        foreach (var (ms, failed) in new[] { (10, false), (30, true), (20, false) })
        {
            var started = recorder.Start();
            clock.Advance(TimeSpan.FromMilliseconds(ms));
            recorder.Record(started, failed, interval: TimeSpan.FromMilliseconds(25));
        }

        var metrics = recorder.Snapshot();
        Assert.Equal((3L, 1L, 1L), (metrics.Runs, metrics.Failures, metrics.Overruns)); // Only the 30 ms run overran 25 ms.
        Assert.Equal(TimeSpan.FromMilliseconds(20), metrics.LastDuration);
        Assert.Equal(TimeSpan.FromMilliseconds(20), metrics.AverageDuration);
        Assert.Equal(TimeSpan.FromMilliseconds(30), metrics.MaxDuration);
        Assert.NotNull(metrics.LastRunAt);
    }

    [Fact]
    public void Describe_GivesNamedRowsWithUnits()
    {
        var metrics = new OperationMetrics(4, 1, TimeSpan.FromMilliseconds(1.5), TimeSpan.FromMilliseconds(2.25), TimeSpan.FromMilliseconds(5), 2, null);

        var rows = metrics.Describe();

        Assert.Equal(["Runs", "Failures", "Last run", "Average run", "Max run", "Overruns"], rows.Select(r => r.Name));
        Assert.Equal((2.25, "ms"), (rows[3].Value, rows[3].Unit));
        Assert.Equal((2.0, "count"), (rows[5].Value, rows[5].Unit));
    }

    [Fact]
    public async Task PollingWorker_ReportsItsPolls_IncludingFailedOnes_AndOverruns()
    {
        var calls = 0;
        await using var worker = new PollingWorker(
            "Metrics",
            TimeSpan.FromMilliseconds(20),
            () =>
            {
                var call = Interlocked.Increment(ref calls);
                if (call == 2)
                {
                    throw new InvalidOperationException("one failure");
                }

                if (call == 3)
                {
                    Thread.Sleep(60); // Longer than the 20 ms interval.
                }
            },
            TimeProvider.System,
            NullLogger.Instance);

        Assert.Equal(OperationMetrics.Empty, worker.Metrics);
        worker.Start();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (worker.Metrics.Runs < 4)
        {
            Assert.True(DateTime.UtcNow < deadline, "The worker did not poll.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        await worker.StopAsync(TestContext.Current.CancellationToken);
        var metrics = worker.Metrics;
        Assert.Equal(1, metrics.Failures);
        Assert.True(metrics.Overruns >= 1, "The 60 ms poll should count as an overrun.");
        Assert.True(metrics.MaxDuration >= TimeSpan.FromMilliseconds(50));
    }
}
