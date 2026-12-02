using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.App.Diagnostics;
using LineageClassicHunter.App.Threading;

namespace LineageClassicHunter.App.ViewModels;

/// <summary>One module row of the Diagnostics window.</summary>
public sealed record ModuleHealthItem(string Module, StatusTone Tone, string Health, string Summary, string Since);

/// <summary>One component row of the performance table.</summary>
public sealed record PerformanceRow(string Component, string Runs, string Average, string Max, string Overruns, string Details);

/// <summary>One label/value line (statistics).</summary>
public sealed record LabeledValue(string Label, string Value);

/// <summary>
/// The Diagnostics window (spec 6.4: advanced information in a separate panel): Module 10's runtime status, performance,
/// error log, hunting statistics and session history, plus the diagnostic report (copy or save).
/// </summary>
/// <remarks>Read-only views of Module 10's services; refreshed when they report changes (marshalled with <see cref="IUiDispatcher"/>).</remarks>
public sealed class DiagnosticsViewModel : ObservableObject, IDisposable
{
    private readonly IRuntimeStatusMonitor _runtime;
    private readonly IPerformanceMonitor _performance;
    private readonly IErrorLog _errors;
    private readonly IHuntingStatisticsMonitor _statistics;
    private readonly IDiagnosticsProvider _diagnostics;
    private readonly IReportExport _export;
    private readonly IUiDispatcher _dispatcher;
    private readonly TimeProvider _timeProvider;
    private StatusTone _overallTone;
    private string _overallText = string.Empty;
    private string _processText = string.Empty;
    private string? _performanceWarnings;
    private string _errorSummary = string.Empty;
    private string? _message;
    private bool _disposed;

    public DiagnosticsViewModel(
        IRuntimeStatusMonitor runtime,
        IPerformanceMonitor performance,
        IErrorLog errors,
        IHuntingStatisticsMonitor statistics,
        IDiagnosticsProvider diagnostics,
        IReportExport export,
        IUiDispatcher dispatcher,
        TimeProvider timeProvider)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _performance = performance ?? throw new ArgumentNullException(nameof(performance));
        _errors = errors ?? throw new ArgumentNullException(nameof(errors));
        _statistics = statistics ?? throw new ArgumentNullException(nameof(statistics));
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _export = export ?? throw new ArgumentNullException(nameof(export));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        RefreshCommand = new RelayCommand(Refresh);
        ClearErrorsCommand = new RelayCommand(_errors.Clear);
        CopyReportCommand = new RelayCommand(CopyReport);
        SaveReportCommand = new RelayCommand(SaveReport);

        _runtime.Changed += OnRuntimeChanged;
        _performance.Changed += OnPerformanceChanged;
        _errors.Changed += OnErrorsChanged;
        _statistics.Changed += OnStatisticsChanged;
        UpdateRuntime();
        UpdatePerformance();
        UpdateErrors();
        UpdateStatistics();
    }

    // ---- Runtime status ----
    public ObservableCollection<ModuleHealthItem> Modules { get; } = [];

    public StatusTone OverallTone
    {
        get => _overallTone;
        private set => SetProperty(ref _overallTone, value);
    }

    public string OverallText
    {
        get => _overallText;
        private set => SetProperty(ref _overallText, value);
    }

    // ---- Performance ----
    public string ProcessText
    {
        get => _processText;
        private set => SetProperty(ref _processText, value);
    }

    public ObservableCollection<PerformanceRow> Performance { get; } = [];

    /// <summary>Current performance warnings, one per line; null when there are none.</summary>
    public string? PerformanceWarnings
    {
        get => _performanceWarnings;
        private set => SetProperty(ref _performanceWarnings, value);
    }

    // ---- Errors ----
    public string ErrorSummary
    {
        get => _errorSummary;
        private set => SetProperty(ref _errorSummary, value);
    }

    /// <summary>Recent warnings and errors, newest first.</summary>
    public ObservableCollection<ErrorEntry> RecentErrors { get; } = [];

    // ---- Statistics ----
    public ObservableCollection<LabeledValue> Statistics { get; } = [];

    /// <summary>Ended sessions, newest first.</summary>
    public ObservableCollection<LabeledValue> History { get; } = [];

    // ---- Commands ----
    public RelayCommand RefreshCommand { get; }

    public RelayCommand ClearErrorsCommand { get; }

    public RelayCommand CopyReportCommand { get; }

    public RelayCommand SaveReportCommand { get; }

    /// <summary>Result of the last copy/save.</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _runtime.Changed -= OnRuntimeChanged;
        _performance.Changed -= OnPerformanceChanged;
        _errors.Changed -= OnErrorsChanged;
        _statistics.Changed -= OnStatisticsChanged;
    }

    /// <summary>File name suggested for a saved report, e.g. <c>hunter-diagnostics-20261202-143000.txt</c>.</summary>
    internal string SuggestedFileName() =>
        "hunter-diagnostics-" + _timeProvider.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt";

    private void Refresh()
    {
        _performance.SampleNow(); // Raises Changed, which updates the table.
        UpdateRuntime();
        UpdateErrors();
        UpdateStatistics();
    }

    private void CopyReport() =>
        Message = _export.CopyToClipboard(_diagnostics.Create().ToText())
            ? "Diagnostic report copied to the clipboard."
            : "The clipboard is in use by another application; try again.";

    private void SaveReport()
    {
        try
        {
            var path = _export.SaveAs(SuggestedFileName(), _diagnostics.Create().ToText());
            Message = path is null ? null : $"Diagnostic report saved to {path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = $"The report could not be saved: {ex.Message}";
        }
    }

    private void OnRuntimeChanged(object? sender, EventArgs e) => _dispatcher.Post(UpdateRuntime);

    private void OnPerformanceChanged(object? sender, EventArgs e) => _dispatcher.Post(UpdatePerformance);

    private void OnErrorsChanged(object? sender, EventArgs e) => _dispatcher.Post(UpdateErrors);

    private void OnStatisticsChanged(object? sender, EventArgs e) => _dispatcher.Post(UpdateStatistics);

    private void UpdateRuntime()
    {
        if (_disposed)
        {
            return;
        }

        var status = _runtime.Current;
        OverallTone = StatusTones.Of(status.Overall);
        OverallText = $"{status.Application}, overall {status.Overall}";
        Replace(Modules, status.Modules.Select(m => new ModuleHealthItem(
            m.Module, StatusTones.Of(m.Health), m.Health.ToString(), m.Summary, m.Since == DateTimeOffset.MinValue ? string.Empty : Clock(m.Since))));
    }

    private void UpdatePerformance()
    {
        if (_disposed)
        {
            return;
        }

        var snapshot = _performance.Current;
        ProcessText = snapshot.Process is { } p
            ? string.Create(CultureInfo.InvariantCulture,
                $"CPU {p.CpuPercent:0.0} % · working set {p.WorkingSetMegabytes:0.0} MB · managed heap {p.ManagedHeapMegabytes:0.0} MB · {p.Threads} threads · {p.Handles} handles · GC {p.Gen0Collections}/{p.Gen1Collections}/{p.Gen2Collections}")
            : "No sample yet.";
        Replace(Performance, snapshot.Metrics.GroupBy(m => m.Component).Select(Row));
        PerformanceWarnings = snapshot.Warnings.Count == 0 ? null : string.Join(Environment.NewLine, snapshot.Warnings);
    }

    private void UpdateErrors()
    {
        if (_disposed)
        {
            return;
        }

        var snapshot = _errors.Current;
        ErrorSummary = string.Create(CultureInfo.InvariantCulture, $"{snapshot.Warnings} warning(s), {snapshot.Errors} error(s), {snapshot.Fatal} fatal")
            + (snapshot.BySource.Count == 0 ? string.Empty : " · " + string.Join(", ", snapshot.BySource.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}")));
        Replace(RecentErrors, snapshot.Recent.Reverse());
    }

    private void UpdateStatistics()
    {
        if (_disposed)
        {
            return;
        }

        var r = _statistics.Current;
        Replace(Statistics, Describe(r));
        Replace(History, _statistics.History.Reverse().Select(h => new LabeledValue(
            h.StartedAt is { } s ? Clock(s) : "-",
            string.Create(CultureInfo.InvariantCulture, $"{h.ActiveTime:h\\:mm\\:ss} active · {h.ConfirmedKills} confirmed, {h.ProbableKills} probable, {h.TargetsLost} lost"))));
    }

    internal static IEnumerable<LabeledValue> Describe(HuntingStatisticsReport r)
    {
        string Rate(double? value) => value is { } v ? v.ToString("0.0", CultureInfo.InvariantCulture) + "/h" : "-";

        yield return new("Session", r.StartedAt is { } started ? Clock(started) + (r.EndedAt is { } ended ? " – " + Clock(ended) : " (running)") : "No session yet");
        yield return new("Active / paused", string.Create(CultureInfo.InvariantCulture, $"{r.ActiveTime:h\\:mm\\:ss} / {r.PausedTime:h\\:mm\\:ss}"));
        yield return new("Kills", string.Create(CultureInfo.InvariantCulture, $"{r.ConfirmedKills} confirmed · {r.ProbableKills} probable (≈{r.EstimatedKills}) · {r.TargetsLost} lost"));
        yield return new("Kills per hour", $"{Rate(r.ConfirmedKillsPerHour)} confirmed · {Rate(r.EstimatedKillsPerHour)} estimated");
        yield return new("Targets", string.Create(CultureInfo.InvariantCulture, $"{r.TargetsAcquired} engaged · {r.TargetsAbandoned} abandoned"));
        yield return new("Average time to kill", r.AverageTimeToKill is { } ttk ? ttk.TotalSeconds.ToString("0.0 s", CultureInfo.InvariantCulture) : "-");
        yield return new("Healing / rests", string.Create(CultureInfo.InvariantCulture, $"{r.HealingUses} / {r.Rests}"));
        yield return new("Errors", r.ErrorsByKind.Count == 0 ? "None" : string.Join(", ", r.ErrorsByKind.Select(kv => $"{kv.Key} {kv.Value}")));
        yield return new("Automatic recoveries", r.AutomaticRecoveries.ToString(CultureInfo.InvariantCulture));
    }

    private static PerformanceRow Row(IGrouping<string, PerformanceMetric> metrics)
    {
        string Value(string name, string unit = "")
        {
            var metric = metrics.FirstOrDefault(m => m.Name == name);
            return metric is null ? "-" : metric.Value.ToString("0.###", CultureInfo.InvariantCulture) + unit;
        }

        string[] standard = ["Runs", "Failures", "Last run", "Average run", "Max run", "Overruns"];
        var details = string.Join(", ", metrics.Where(m => !standard.Contains(m.Name))
            .Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Name} {m.Value:0.###}{(m.Unit == "count" ? string.Empty : " " + m.Unit)}")));
        var failures = Value("Failures");
        if (failures is not ("-" or "0"))
        {
            details = $"Failures {failures}" + (details.Length == 0 ? string.Empty : ", " + details);
        }

        return new PerformanceRow(metrics.Key, Value("Runs"), Value("Average run", " ms"), Value("Max run", " ms"), Value("Overruns"), details);
    }

    private static string Clock(DateTimeOffset value) => value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        var list = items.ToList();
        if (target.SequenceEqual(list))
        {
            return;
        }

        target.Clear();
        foreach (var item in list)
        {
            target.Add(item);
        }
    }
}
