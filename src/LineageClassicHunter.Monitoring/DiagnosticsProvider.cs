using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using Microsoft.Extensions.Configuration;

namespace LineageClassicHunter.Monitoring;

/// <summary>
/// Default <see cref="IDiagnosticsProvider"/>. Reads only public snapshots and the configuration; never secrets.
/// Paths under the user's profile are shortened to <c>%LOCALAPPDATA%</c>, <c>%APPDATA%</c> or <c>%USERPROFILE%</c>.
/// </summary>
internal sealed class DiagnosticsProvider(
    IConfiguration configuration,
    IRuntimeStatusMonitor runtime,
    IPerformanceMonitor performance,
    IErrorLog errors,
    IHuntingStatisticsMonitor statistics,
    IActivityLogger activity,
    IProcessMonitor process,
    IWindowTracker window,
    IMemoryInspector memory,
    IGameStateProvider gameState,
    IHuntingEngine hunting,
    IAutomationEngine automation,
    TimeProvider timeProvider) : IDiagnosticsProvider
{
    public const int RecentErrors = 5;
    public const int RecentActivity = 10;

    public DiagnosticReport Create()
    {
        var now = timeProvider.GetUtcNow();
        var status = runtime.Current;
        var sections = new List<DiagnosticSection>
        {
            Application(status, now),
            Environment(),
            Game(),
            Configuration(),
            new("Module health", [.. status.Modules.Select(m => new DiagnosticEntry(m.Module, $"{m.Health}: {m.Summary}"))]),
            Performance(performance.Current),
            Errors(errors.Current),
            Statistics(statistics.Current),
            new("Recent activity", [.. activity.GetRecent().TakeLast(RecentActivity).Select(r => new DiagnosticEntry(Time(r.Timestamp), $"{r.Kind}: {r.Message}"))]),
        };

        var hints = Hints();
        if (hints.Count > 0)
        {
            sections.Insert(1, new DiagnosticSection("Hints", hints));
        }

        return new DiagnosticReport(now, sections);
    }

    /// <summary>Replaces the user's profile folders at the start of <paramref name="path"/> with environment-variable names.</summary>
    internal static string ShortenPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "-";
        }

        foreach (var (variable, folder) in new[]
        {
            ("%LOCALAPPDATA%", System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData)),
            ("%APPDATA%", System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData)),
            ("%USERPROFILE%", System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile)),
        })
        {
            if (!string.IsNullOrEmpty(folder) && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            {
                return variable + path[folder.Length..];
            }
        }

        return path;
    }

    private static DiagnosticSection Application(RuntimeStatus status, DateTimeOffset now)
    {
        using var current = Process.GetCurrentProcess();
        var started = new DateTimeOffset(current.StartTime);
        return new DiagnosticSection("Application",
        [
            new("Version", Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown"),
            new("Started", Time(started)),
            new("Uptime", (now - started).ToString(@"d\.hh\:mm\:ss", CultureInfo.InvariantCulture)),
            new("State", status.Application.ToString()),
            new("Overall health", status.Overall.ToString()),
        ]);
    }

    private static DiagnosticSection Environment() => new("Environment",
    [
        new("Operating system", RuntimeInformation.OSDescription),
        new(".NET", RuntimeInformation.FrameworkDescription),
        new("Process", $"{RuntimeInformation.ProcessArchitecture}, {(System.Environment.Is64BitProcess ? "64" : "32")}-bit"),
        new("Elevated", Yes(System.Environment.IsPrivilegedProcess)),
        new("Logical processors", System.Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture)),
        new("Culture", CultureInfo.CurrentCulture.Name),
    ]);

    private DiagnosticSection Game()
    {
        var p = process.Current;
        var w = window.Current;
        var m = memory.Current;
        var s = gameState.Current;
        var entries = new List<DiagnosticEntry>
        {
            new("Process", p.Process is { } info
                ? string.Create(CultureInfo.InvariantCulture, $"{p.Status}: {info.ProcessName} (PID {info.ProcessId}, {info.Bitness})")
                : $"{p.Status}{(p.Detail is null ? string.Empty : ": " + p.Detail)}"),
        };
        if (p.Process is { } selected)
        {
            entries.Add(new("Executable", ShortenPath(selected.ExecutablePath)));
            if (selected.IsInformationRestricted)
            {
                entries.Add(new("Restricted", selected.RestrictionReason ?? "yes"));
            }
        }

        entries.Add(new("Window", w.Window is { } win
            ? string.Create(CultureInfo.InvariantCulture,
                $"{win.ClientBounds.Width}x{win.ClientBounds.Height} client, DPI {win.Dpi}, {win.State}, foreground: {Yes(win.IsForeground)}, responding: {Yes(win.IsResponding)}")
            : w.Status.ToString()));
        entries.Add(new("Memory", m.Status == MemoryInspectionStatus.Attached
            ? string.Create(CultureInfo.InvariantCulture, $"Attached ({m.Bitness}), {m.ValidFieldCount}/{m.Fields.Count} fields valid, {m.Collections.Count} collection(s)")
            : $"{m.Status}{(m.Detail is null ? string.Empty : ": " + m.Detail)}"));
        entries.Add(new("Game state", string.Create(CultureInfo.InvariantCulture, $"{s.Status}, {s.Issues.Count} issue(s)")));
        entries.AddRange(s.Issues.Take(RecentErrors).Select(i => new DiagnosticEntry("  Issue", $"{i.Severity}: {i.Subject}: {i.Message}")));
        entries.Add(new("Visual verification", string.Join(", ", new[] { ("HP", s.Verification.Hp), ("MP", s.Verification.Mp), ("Alive", s.Verification.Alive) }
            .Select(f => $"{f.Item1} {f.Item2.Status}{(f.Item2.Detail is null ? string.Empty : $" ({f.Item2.Detail})")}"))));
        entries.Add(new("Providers", s.Providers.Count == 0 ? "-" : string.Join(", ", s.Providers.Select(pr => $"{pr.Name} ({(pr.IsAvailable ? "available" : "unavailable")})"))));
        var h = hunting.Current;
        entries.Add(new("Hunting", h.State == HuntingState.Error ? $"Error ({h.ErrorKind}): {h.Reason}" : $"{h.State}: {h.Reason}"));
        var a = automation.Current;
        entries.Add(new("Automation", $"{a.Status}{(a.Detail is null ? string.Empty : ": " + a.Detail)}"));
        return new DiagnosticSection("Game connection", entries);
    }

    /// <summary>A non-sensitive summary of the effective configuration.</summary>
    private DiagnosticSection Configuration()
    {
        string Value(string key) => configuration[key] is { Length: > 0 } value ? value : "-";
        string List(string key) => configuration.GetSection(key).GetChildren().Select(c => c.Value).OfType<string>().ToList() is { Count: > 0 } items
            ? string.Join(", ", items)
            : "-";
        int Count(string key) => configuration.GetSection(key).GetChildren().Count();

        return new DiagnosticSection("Configuration",
        [
            new("Game process names", List("WindowsIntegration:GameProcessNames")),
            new("Window filters", $"class: {Value("WindowsIntegration:WindowClassName")}, title contains: {Value("WindowsIntegration:WindowTitleContains")}"),
            new("Game data source", Value("GameState:DataSource")),
            new("Memory inspection", string.Create(CultureInfo.InvariantCulture,
                $"enabled: {Value("MemoryInspection:Enabled")}, {Count("MemoryInspection:Fields")} field(s), {Count("MemoryInspection:Collections")} collection(s)")),
            new("Detection", string.Create(CultureInfo.InvariantCulture, $"enabled: {Value("Detection:Enabled")}, {Count("Detection:Templates")} template(s)")),
            new("Screen projection", $"{Value("ScreenProjection:Mode")} {Value("ScreenProjection:TileWidth")}x{Value("ScreenProjection:TileHeight")}"),
            new("Automation", $"enabled: {Value("Automation:Enabled")}, heal key: {Value("Automation:Keys:Heal")}, rest key: {Value("Automation:Keys:Rest")}"),
        ]);
    }

    private static DiagnosticSection Performance(PerformanceSnapshot snapshot)
    {
        var entries = new List<DiagnosticEntry>();
        if (snapshot.Process is { } p)
        {
            entries.Add(new("Process", string.Create(CultureInfo.InvariantCulture,
                $"CPU {p.CpuPercent} %, working set {p.WorkingSetMegabytes} MB, private {p.PrivateMegabytes} MB, managed heap {p.ManagedHeapMegabytes} MB, {p.Threads} threads, {p.Handles} handles, GC {p.Gen0Collections}/{p.Gen1Collections}/{p.Gen2Collections}")));
        }

        foreach (var component in snapshot.Metrics.GroupBy(m => m.Component))
        {
            entries.Add(new(component.Key, string.Join(", ", component.Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Name} {m.Value}{(m.Unit == "count" ? string.Empty : " " + m.Unit)}")))));
        }

        entries.AddRange(snapshot.Warnings.Select(w => new DiagnosticEntry("Warning", w)));
        if (entries.Count == 0)
        {
            entries.Add(new("Samples", "none yet"));
        }

        return new DiagnosticSection("Performance", entries);
    }

    private static DiagnosticSection Errors(ErrorLogSnapshot snapshot)
    {
        var entries = new List<DiagnosticEntry>
        {
            new("Counts", string.Create(CultureInfo.InvariantCulture, $"{snapshot.Warnings} warning(s), {snapshot.Errors} error(s), {snapshot.Fatal} fatal")),
        };
        if (snapshot.BySource.Count > 0)
        {
            entries.Add(new("By source", string.Join(", ", snapshot.BySource.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"))));
        }

        entries.AddRange(snapshot.Recent.TakeLast(RecentErrors).Select(e => new DiagnosticEntry(
            Time(e.Timestamp),
            $"{e.Level} {e.Source}: {e.Message}{(e.ExceptionType is null ? string.Empty : $" ({e.ExceptionType}: {e.ExceptionMessage})")}")));
        return new DiagnosticSection("Errors", entries);
    }

    private static DiagnosticSection Statistics(HuntingStatisticsReport r) => new("Hunting statistics",
    [
        new("Session", r.StartedAt is { } started ? $"{Time(started)}{(r.EndedAt is { } ended ? " - " + Time(ended) : " (running)")}" : "none"),
        new("Active / paused", $"{r.ActiveTime:hh\\:mm\\:ss} / {r.PausedTime:hh\\:mm\\:ss}"),
        new("Kills", string.Create(CultureInfo.InvariantCulture, $"{r.ConfirmedKills} confirmed, {r.ProbableKills} probable ({r.EstimatedKills} estimated), {r.TargetsLost} lost")),
        new("Kills per hour", r.ConfirmedKillsPerHour is { } c ? string.Create(CultureInfo.InvariantCulture, $"{c:0.0} confirmed, {r.EstimatedKillsPerHour:0.0} estimated") : "-"),
        new("Targets", string.Create(CultureInfo.InvariantCulture, $"{r.TargetsAcquired} engaged, {r.TargetsAbandoned} abandoned")),
        new("Average time to kill", r.AverageTimeToKill is { } ttk ? ttk.TotalSeconds.ToString("0.0 s", CultureInfo.InvariantCulture) : "-"),
        new("Healing / rests", string.Create(CultureInfo.InvariantCulture, $"{r.HealingUses} / {r.Rests}")),
        new("Errors", r.ErrorsByKind.Count == 0 ? "none" : string.Join(", ", r.ErrorsByKind.Select(kv => $"{kv.Key} {kv.Value}"))),
        new("Automatic recoveries", r.AutomaticRecoveries.ToString(CultureInfo.InvariantCulture)),
    ]);

    /// <summary>Plain-language explanations of common problems visible in the current state.</summary>
    private List<DiagnosticEntry> Hints()
    {
        var hints = new List<DiagnosticEntry>();
        if (automation.Current.Status == AutomationStatus.Faulted && !System.Environment.IsPrivilegedProcess)
        {
            hints.Add(new("Input blocked", "Windows rejected input. If the game runs as administrator, Windows blocks input from a non-elevated application (UIPI); run both at the same level."));
        }

        if (process.Current.Status == GameProcessStatus.NotConfigured)
        {
            hints.Add(new("No game configured", "Set the game's process name (Settings, or WindowsIntegration:GameProcessNames)."));
        }

        if (memory.Current.Status == MemoryInspectionStatus.AccessDenied)
        {
            hints.Add(new("Memory access denied", "Windows refused read access to the game process. This is reported, never circumvented."));
        }

        if (gameState.Current.Verification.Overall == VerificationStatus.Mismatch)
        {
            hints.Add(new("Memory/screen mismatch", "Memory and screen disagree persistently: a memory offset has probably changed (e.g. after a game update)."));
        }

        if (memory.Current is { Status: MemoryInspectionStatus.Attached } m && m.ValidFieldCount < m.Fields.Count)
        {
            hints.Add(new("Invalid memory fields", "Some configured fields read invalid values; offsets may have changed with a game update."));
        }

        return hints;
    }

    private static string Time(DateTimeOffset value) => value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Yes(bool value) => value ? "yes" : "no";
}
