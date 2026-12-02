namespace LineageClassicHunter.Abstractions.Monitoring;

/// <summary>One performance measurement of a component.</summary>
/// <param name="Component">Module or component name, e.g. "Game State".</param>
/// <param name="Name">Metric name, e.g. "Average poll".</param>
/// <param name="Value">Numeric value.</param>
/// <param name="Unit">Unit, e.g. "ms", "count", "%".</param>
public sealed record PerformanceMetric(string Component, string Name, double Value, string Unit);

/// <summary>
/// A component that can report its own performance metrics (Module 10, performance monitoring). Modules register their
/// lifecycle participant as a source; the performance monitor pulls them (modules do not depend on Module 10).
/// </summary>
/// <remarks><see cref="Sample"/> must be fast and must not throw for normal conditions.</remarks>
public interface IPerformanceSource
{
    /// <summary>Component name used for its metrics.</summary>
    string Name { get; }

    /// <summary>Current metrics (cumulative counters and recent timings).</summary>
    IReadOnlyList<PerformanceMetric> Sample();
}

/// <summary>Resource usage of the application process.</summary>
/// <param name="CpuPercent">CPU use since the previous sample, as a percentage of all logical processors.</param>
/// <param name="WorkingSetMegabytes">Working set.</param>
/// <param name="PrivateMegabytes">Private memory.</param>
/// <param name="ManagedHeapMegabytes">Managed heap size.</param>
/// <param name="Threads">Thread count.</param>
/// <param name="Handles">Handle count.</param>
/// <param name="Gen0Collections">Garbage collections of generation 0 since start.</param>
/// <param name="Gen1Collections">Generation 1 collections since start.</param>
/// <param name="Gen2Collections">Generation 2 collections since start.</param>
public sealed record ProcessResources(
    double CpuPercent,
    double WorkingSetMegabytes,
    double PrivateMegabytes,
    double ManagedHeapMegabytes,
    int Threads,
    int Handles,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections);

/// <summary>One performance sample of the whole application.</summary>
/// <param name="Timestamp">When it was taken (MinValue before the first sample).</param>
/// <param name="Process">Process resource usage; null before the first sample.</param>
/// <param name="Metrics">Every source's metrics.</param>
/// <param name="Warnings">Current performance warnings, e.g. a worker repeatedly exceeding its interval.</param>
public sealed record PerformanceSnapshot(
    DateTimeOffset Timestamp,
    ProcessResources? Process,
    IReadOnlyList<PerformanceMetric> Metrics,
    IReadOnlyList<string> Warnings)
{
    public static PerformanceSnapshot Initial { get; } = new(DateTimeOffset.MinValue, null, [], []);
}

/// <summary>
/// Module 10 (Logging &amp; Monitoring), Performance Monitoring: periodically samples every <see cref="IPerformanceSource"/>
/// and the process's resource usage, and warns when a worker persistently overruns its interval.
/// </summary>
public interface IPerformanceMonitor
{
    PerformanceSnapshot Current { get; }

    /// <summary>Raised after each sample. May be raised on any thread.</summary>
    event EventHandler? Changed;

    /// <summary>Takes a sample now and returns it.</summary>
    PerformanceSnapshot SampleNow();
}
