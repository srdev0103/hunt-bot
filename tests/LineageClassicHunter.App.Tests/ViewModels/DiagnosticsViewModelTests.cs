using System.IO;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.App.Tests.Fakes;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Tests.ViewModels;

public sealed class DiagnosticsViewModelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeRuntimeStatus _runtime = new();
    private readonly FakePerformanceMonitor _performance = new();
    private readonly FakeErrorLog _errors = new();
    private readonly FakeStatisticsMonitor _statistics = new();
    private readonly FakeDiagnostics _diagnostics = new();
    private readonly FakeReportExport _export = new();
    private readonly FrozenTimeProvider _time = new();

    private DiagnosticsViewModel Create() =>
        new(_runtime, _performance, _errors, _statistics, _diagnostics, _export, new ImmediateUiDispatcher(), _time);

    [Fact]
    public void ModuleHealth_ShowsEveryModuleWithItsTone_AndTheOverallStatus()
    {
        using var vm = Create();

        _runtime.Publish(new RuntimeStatus(T0, ApplicationState.Running,
        [
            new ModuleHealth("Game process", HealthLevel.Good, "Running: lineage (PID 7)", T0),
            new ModuleHealth("Hunting Engine", HealthLevel.Error, "Error (GameUnavailable)", T0),
        ]));

        Assert.Equal([StatusTone.Good, StatusTone.Error], vm.Modules.Select(m => m.Tone));
        Assert.Equal("Error (GameUnavailable)", vm.Modules[1].Summary);
        Assert.Equal(StatusTone.Error, vm.OverallTone);
        Assert.Equal("Running, overall Error", vm.OverallText);
    }

    [Fact]
    public void Performance_IsOneRowPerComponent_WithExtraMetricsAsDetails_AndWarnings()
    {
        using var vm = Create();
        Assert.Equal("No sample yet.", vm.ProcessText);

        _performance.Publish(new PerformanceSnapshot(T0, new ProcessResources(12.5, 150, 120, 40, 30, 500, 10, 2, 1),
        [
            new("Detection", "Runs", 42, "count"),
            new("Detection", "Failures", 1, "count"),
            new("Detection", "Average run", 12.345, "ms"),
            new("Detection", "Max run", 40, "ms"),
            new("Detection", "Overruns", 3, "count"),
            new("Detection", "Frame analysis", 11.5, "ms"),
            new("Automation", "Runs", 900, "count"),
            new("Automation", "Inputs sent", 25, "count"),
        ],
        ["Detection: its work took longer than its interval in 3 consecutive samples."]));

        Assert.Contains("CPU 12.5 %", vm.ProcessText, StringComparison.Ordinal);
        var detection = vm.Performance.Single(r => r.Component == "Detection");
        Assert.Equal(("42", "12.345 ms", "40 ms", "3"), (detection.Runs, detection.Average, detection.Max, detection.Overruns));
        Assert.Equal("Failures 1, Frame analysis 11.5 ms", detection.Details);
        Assert.Equal("Inputs sent 25", vm.Performance.Single(r => r.Component == "Automation").Details);
        Assert.Contains("consecutive samples", vm.PerformanceWarnings, StringComparison.Ordinal);
    }

    [Fact]
    public void Errors_ShowTheCounts_NewestFirst_AndCanBeCleared()
    {
        using var vm = Create();
        var older = new ErrorEntry(T0, ActivityLevel.Warning, "GameStateManager", "Provider failed", null, null);
        var newer = new ErrorEntry(T0.AddSeconds(5), ActivityLevel.Error, "AutomationEngine", "Input failed", "Win32Exception", "denied");

        _errors.Publish(new ErrorLogSnapshot(1, 1, 0, new Dictionary<string, int> { ["GameStateManager"] = 1, ["AutomationEngine"] = 1 }, [older, newer], T0, T0.AddSeconds(5)));

        Assert.StartsWith("1 warning(s), 1 error(s), 0 fatal · ", vm.ErrorSummary, StringComparison.Ordinal);
        Assert.Equal([newer, older], vm.RecentErrors);

        vm.ClearErrorsCommand.Execute(null);
        Assert.Empty(vm.RecentErrors);
        Assert.Equal("0 warning(s), 0 error(s), 0 fatal", vm.ErrorSummary);
    }

    [Fact]
    public void Statistics_ShowConfirmedProbableAndLostSeparately_AndTheSessionHistory()
    {
        using var vm = Create();
        var report = HuntingStatisticsReport.Empty with
        {
            StartedAt = T0,
            ActiveTime = TimeSpan.FromMinutes(30),
            ConfirmedKills = 6,
            ProbableKills = 2,
            TargetsLost = 1,
            AverageTimeToKill = TimeSpan.FromSeconds(7.5),
            ErrorsByKind = new Dictionary<HuntingErrorKind, int> { [HuntingErrorKind.GameUnavailable] = 1 },
        };
        _statistics.Sessions.Add(report with { EndedAt = T0.AddHours(1) });

        _statistics.Publish(report);

        var rows = vm.Statistics.ToDictionary(r => r.Label, r => r.Value);
        Assert.Equal("6 confirmed · 2 probable (≈8) · 1 lost", rows["Kills"]);
        Assert.Equal("12.0/h confirmed · 16.0/h estimated", rows["Kills per hour"]);
        Assert.Equal("7.5 s", rows["Average time to kill"]);
        Assert.Equal("GameUnavailable 1", rows["Errors"]);
        Assert.Contains("6 confirmed, 2 probable, 1 lost", Assert.Single(vm.History).Value, StringComparison.Ordinal);
    }

    [Fact]
    public void Refresh_TakesAPerformanceSampleNow()
    {
        using var vm = Create();

        vm.RefreshCommand.Execute(null);

        Assert.Equal(1, _performance.Samples);
    }

    [Fact]
    public void CopyReport_CopiesTheDiagnosticReportText()
    {
        using var vm = Create();

        vm.CopyReportCommand.Execute(null);

        Assert.Contains("== Test ==", _export.Copied, StringComparison.Ordinal);
        Assert.Equal("Diagnostic report copied to the clipboard.", vm.Message);

        _export.ClipboardAvailable = false;
        vm.CopyReportCommand.Execute(null);
        Assert.Contains("clipboard is in use", vm.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveReport_SavesUnderATimestampedName_OrExplainsWhyNot()
    {
        using var vm = Create();

        vm.SaveReportCommand.Execute(null);
        Assert.StartsWith("hunter-diagnostics-", _export.Saved!.Value.FileName, StringComparison.Ordinal);
        Assert.EndsWith(".txt", _export.Saved.Value.FileName, StringComparison.Ordinal);
        Assert.Equal(@"Diagnostic report saved to C:\Reports\report.txt.", vm.Message);

        _export.SavePath = null; // Cancelled.
        vm.SaveReportCommand.Execute(null);
        Assert.Null(vm.Message);

        _export.SaveFailure = new IOException("disk full");
        vm.SaveReportCommand.Execute(null);
        Assert.Equal("The report could not be saved: disk full", vm.Message);
    }

    [Fact]
    public void Dispose_Unsubscribes()
    {
        var vm = Create();
        Assert.True(_runtime.HasSubscribers && _performance.HasSubscribers && _errors.HasSubscribers && _statistics.HasSubscribers);

        vm.Dispose();

        Assert.False(_runtime.HasSubscribers || _performance.HasSubscribers || _errors.HasSubscribers || _statistics.HasSubscribers);
    }
}
