namespace LineageClassicHunter.Infrastructure.Hosting;

/// <summary>Timing counters of a repeated operation, e.g. a <see cref="PollingWorker"/>'s polls (Module 10 performance monitoring).</summary>
/// <param name="Runs">Runs completed (successfully or not).</param>
/// <param name="Failures">Runs that failed.</param>
/// <param name="LastDuration">Duration of the last run.</param>
/// <param name="AverageDuration">Average run duration.</param>
/// <param name="MaxDuration">Longest run.</param>
/// <param name="Overruns">Runs that took longer than their interval (polling workers only).</param>
/// <param name="LastRunAt">When the last run finished.</param>
public sealed record OperationMetrics(
    long Runs,
    long Failures,
    TimeSpan LastDuration,
    TimeSpan AverageDuration,
    TimeSpan MaxDuration,
    long Overruns,
    DateTimeOffset? LastRunAt)
{
    public static OperationMetrics Empty { get; } = new(0, 0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, 0, null);

    /// <summary>The metrics as (name, value, unit) rows, so modules can report them without this project knowing the contract.</summary>
    public IReadOnlyList<(string Name, double Value, string Unit)> Describe() =>
    [
        ("Runs", Runs, "count"),
        ("Failures", Failures, "count"),
        ("Last run", Math.Round(LastDuration.TotalMilliseconds, 3), "ms"),
        ("Average run", Math.Round(AverageDuration.TotalMilliseconds, 3), "ms"),
        ("Max run", Math.Round(MaxDuration.TotalMilliseconds, 3), "ms"),
        ("Overruns", Overruns, "count"),
    ];
}

/// <summary>Thread-safe recorder behind <see cref="OperationMetrics"/>.</summary>
public sealed class OperationRecorder(TimeProvider timeProvider)
{
    private readonly Lock _sync = new();
    private long _runs;
    private long _failures;
    private long _overruns;
    private TimeSpan _last;
    private TimeSpan _total;
    private TimeSpan _max;
    private DateTimeOffset? _lastRunAt;

    /// <summary>Starts timing one run; pass the result to <see cref="Record"/> when it ends.</summary>
    public long Start() => timeProvider.GetTimestamp();

    /// <summary>Records a run that started at <paramref name="startTimestamp"/> (from <see cref="Start"/>).</summary>
    public TimeSpan Record(long startTimestamp, bool failed = false, TimeSpan? interval = null)
    {
        var duration = timeProvider.GetElapsedTime(startTimestamp);
        lock (_sync)
        {
            _runs++;
            _failures += failed ? 1 : 0;
            _overruns += interval is { } limit && duration > limit ? 1 : 0;
            _last = duration;
            _total += duration;
            _max = duration > _max ? duration : _max;
            _lastRunAt = timeProvider.GetUtcNow();
        }

        return duration;
    }

    public OperationMetrics Snapshot()
    {
        lock (_sync)
        {
            return _runs == 0
                ? OperationMetrics.Empty
                : new OperationMetrics(_runs, _failures, _last, _total / _runs, _max, _overruns, _lastRunAt);
        }
    }
}
