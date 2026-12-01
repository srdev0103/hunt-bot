using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LineageClassicHunter.Infrastructure.Hosting.Tests;

public sealed class PollingWorkerTests
{
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(20);

    private static PollingWorker Create(Action poll, ILogger? logger = null) =>
        new("Test", Fast, poll, TimeProvider.System, logger ?? NullLogger.Instance);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Condition not met in time.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Start_PollsImmediatelyAndRepeatedly_UntilStopped()
    {
        var count = 0;
        await using var worker = Create(() => Interlocked.Increment(ref count));

        worker.Start();
        await WaitUntilAsync(() => Volatile.Read(ref count) >= 3);
        Assert.True(worker.IsRunning);

        await worker.StopAsync(TestContext.Current.CancellationToken);
        var stoppedAt = Volatile.Read(ref count);
        await Task.Delay(150, TestContext.Current.CancellationToken);

        Assert.False(worker.IsRunning);
        Assert.Equal(stoppedAt, Volatile.Read(ref count));
    }

    [Fact]
    public async Task Start_Twice_Throws_ButRestartAfterStopWorks()
    {
        var count = 0;
        await using var worker = Create(() => Interlocked.Increment(ref count));
        worker.Start();

        Assert.Throws<InvalidOperationException>(worker.Start);

        await worker.StopAsync(TestContext.Current.CancellationToken);
        worker.Start();
        Assert.True(worker.IsRunning);
    }

    [Fact]
    public async Task PollExceptions_AreLogged_AndPollingContinues()
    {
        var count = 0;
        var logger = new CountingLogger();
        await using var worker = Create(
            () =>
            {
                if (Interlocked.Increment(ref count) % 2 == 1)
                {
                    throw new InvalidOperationException("boom");
                }
            },
            logger);

        worker.Start();
        await WaitUntilAsync(() => Volatile.Read(ref count) >= 4);

        Assert.True(logger.Errors >= 2);
        Assert.True(worker.IsRunning);
    }

    [Fact]
    public async Task ObjectDisposedException_EndsTheLoopQuietly()
    {
        var logger = new CountingLogger();
        await using var worker = Create(() => throw new ObjectDisposedException("dependency"), logger);

        worker.Start();
        await WaitUntilAsync(() => !worker.IsRunning);

        Assert.Equal(0, logger.Errors);
    }

    [Fact]
    public async Task StopAndDispose_AreIdempotent_AndSafeBeforeStart()
    {
        var worker = Create(() => { });
        await worker.StopAsync(TestContext.Current.CancellationToken);
        worker.Dispose();

        worker.Start();
        worker.Dispose();
        worker.Dispose();
        await worker.StopAsync(TestContext.Current.CancellationToken);

        Assert.False(worker.IsRunning);
    }

    [Fact]
    public async Task AsyncPoll_IsAwaited_AndItsTokenIsCancelledOnStop()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedCancellation = false;
        await using var worker = new PollingWorker(
            "Async",
            Fast,
            async token =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException)
                {
                    observedCancellation = true;
                    throw;
                }
            },
            TimeProvider.System,
            NullLogger.Instance);

        worker.Start();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await worker.StopAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(observedCancellation);
        Assert.False(worker.IsRunning);
    }

    [Fact]
    public void InvalidArguments_AreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PollingWorker("x", TimeSpan.Zero, () => { }, TimeProvider.System, NullLogger.Instance));
        Assert.Throws<ArgumentException>(() => new PollingWorker(" ", Fast, () => { }, TimeProvider.System, NullLogger.Instance));
    }

    private sealed class CountingLogger : ILogger
    {
        private int _errors;

        public int Errors => Volatile.Read(ref _errors);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                Interlocked.Increment(ref _errors);
            }
        }
    }
}
