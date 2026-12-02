using System.Globalization;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Infrastructure.Hosting;
using LineageClassicHunter.Monitoring.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Monitoring;

/// <summary>
/// Default <see cref="IPerformanceMonitor"/>: every <see cref="MonitoringSettings.SampleIntervalSeconds"/> it pulls every
/// registered <see cref="IPerformanceSource"/> (the modules) and reads the process's resource usage.
/// </summary>
/// <remarks>
/// A source whose "Overruns" counter grows in <see cref="MonitoringSettings.OverrunWarningSamples"/> consecutive samples
/// (its work keeps taking longer than its interval) gets a warning, logged once until it recovers. A source that fails to
/// report is isolated and listed as a warning.
/// </remarks>
internal sealed partial class PerformanceMonitor : IPerformanceMonitor, IAsyncDisposable, IDisposable
{
    public const string OverrunsMetric = "Overruns";

    private readonly IReadOnlyList<IPerformanceSource> _sources;
    private readonly IProcessResourceProbe _probe;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PerformanceMonitor> _logger;
    private readonly int _warningSamples;
    private readonly PollingWorker _worker;
    private readonly Lock _sync = new();
    private readonly Dictionary<string, double> _lastOverruns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _overrunStreak = new(StringComparer.Ordinal);
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private PerformanceSnapshot _current = PerformanceSnapshot.Initial;
    private (TimeSpan Cpu, long Timestamp)? _lastCpu;

    public PerformanceMonitor(
        IEnumerable<IPerformanceSource> sources,
        IProcessResourceProbe probe,
        IOptions<MonitoringSettings> settings,
        TimeProvider timeProvider,
        ILogger<PerformanceMonitor> logger)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _sources = [.. sources];
        _probe = probe;
        _timeProvider = timeProvider;
        _logger = logger;
        _warningSamples = settings.Value.OverrunWarningSamples;
        _worker = new PollingWorker("Performance monitoring", settings.Value.SampleInterval, () => SampleNow(), timeProvider, logger);
    }

    public PerformanceSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event EventHandler? Changed;

    public void Start()
    {
        if (!_worker.IsRunning)
        {
            _worker.Start();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken = default) => _worker.StopAsync(cancellationToken);

    public PerformanceSnapshot SampleNow()
    {
        var metrics = new List<PerformanceMetric>();
        var warnings = new List<string>();
        foreach (var source in _sources)
        {
            try
            {
                metrics.AddRange(source.Sample());
            }
            catch (Exception ex)
            {
                warnings.Add($"{source.Name}: metrics unavailable ({ex.Message}).");
            }
        }

        ProcessResources? process;
        try
        {
            process = ReadProcess();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            process = null;
            warnings.Add($"Process resources unavailable ({ex.Message}).");
        }

        PerformanceSnapshot next;
        List<string> newlyWarned;
        lock (_sync)
        {
            newlyWarned = TrackOverruns(metrics, warnings);
            next = new PerformanceSnapshot(_timeProvider.GetUtcNow(), process, metrics, warnings);
            _current = next;
        }

        foreach (var warning in newlyWarned)
        {
            LogPersistentOverrun(warning);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return next;
    }

    public ValueTask DisposeAsync() => _worker.DisposeAsync();

    public void Dispose() => _worker.Dispose();

    /// <summary>Updates the overrun streaks; adds current warnings; returns the warnings that are new (to be logged once).</summary>
    private List<string> TrackOverruns(List<PerformanceMetric> metrics, List<string> warnings)
    {
        var newlyWarned = new List<string>();
        foreach (var overruns in metrics.Where(m => m.Name == OverrunsMetric))
        {
            var grew = _lastOverruns.TryGetValue(overruns.Component, out var last) && overruns.Value > last;
            _lastOverruns[overruns.Component] = overruns.Value;
            var streak = grew ? _overrunStreak.GetValueOrDefault(overruns.Component) + 1 : 0;
            _overrunStreak[overruns.Component] = streak;

            if (streak >= _warningSamples)
            {
                var warning = string.Create(CultureInfo.InvariantCulture,
                    $"{overruns.Component}: its work took longer than its interval in {streak} consecutive samples.");
                warnings.Add(warning);
                if (_warned.Add(overruns.Component))
                {
                    newlyWarned.Add(warning);
                }
            }
            else
            {
                _warned.Remove(overruns.Component);
            }
        }

        return newlyWarned;
    }

    private ProcessResources ReadProcess()
    {
        var counters = _probe.Read();
        var now = _timeProvider.GetTimestamp();
        double cpu = 0;
        lock (_sync) // SampleNow may run on the worker and on the UI (a report) at the same time.
        {
            if (_lastCpu is { } last)
            {
                var wall = _timeProvider.GetElapsedTime(last.Timestamp, now);
                if (wall > TimeSpan.Zero)
                {
                    cpu = (counters.TotalProcessorTime - last.Cpu).TotalMilliseconds / wall.TotalMilliseconds / Environment.ProcessorCount * 100;
                }
            }

            _lastCpu = (counters.TotalProcessorTime, now);
        }
        const double Mb = 1024 * 1024;
        return new ProcessResources(
            Math.Round(Math.Clamp(cpu, 0, 100), 1),
            Math.Round(counters.WorkingSetBytes / Mb, 1),
            Math.Round(counters.PrivateBytes / Mb, 1),
            Math.Round(GC.GetTotalMemory(forceFullCollection: false) / Mb, 1),
            counters.Threads,
            counters.Handles,
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Performance: {Warning}")]
    private partial void LogPersistentOverrun(string warning);
}
