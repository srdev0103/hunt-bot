using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.App.ViewModels;

/// <summary>Converts Windows Integration snapshots into short dashboard text.</summary>
public static class GameStatusFormatter
{
    public const string CheckingText = "Checking…";
    public const string Separator = " · ";

    public static string FormatProcess(GameProcessSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Status switch
        {
            GameProcessStatus.Unknown => CheckingText,
            GameProcessStatus.NotConfigured => "Not configured",
            GameProcessStatus.NotRunning => "Not running",
            GameProcessStatus.SelectionRequired => $"{snapshot.Candidates.Count} instances running – selection required",
            GameProcessStatus.Running when snapshot.Process is { } process => FormatRunningProcess(process),
            GameProcessStatus.Error => $"Error: {snapshot.Detail}",
            _ => snapshot.Status.ToString(),
        };
    }

    public static string FormatWindow(GameWindowSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Status switch
        {
            GameWindowStatus.Unknown => CheckingText,
            GameWindowStatus.NoProcess => DashboardViewModel.NotAvailableText,
            GameWindowStatus.NotFound => "Not found",
            GameWindowStatus.Available when snapshot.Window is { } window => FormatAvailableWindow(window),
            GameWindowStatus.Error => $"Error: {snapshot.Detail}",
            _ => snapshot.Status.ToString(),
        };
    }

    public static string FormatMemory(MemoryInspectionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Status switch
        {
            MemoryInspectionStatus.Unknown => CheckingText,
            MemoryInspectionStatus.Disabled => "Disabled",
            MemoryInspectionStatus.NoProcess => DashboardViewModel.NotAvailableText,
            MemoryInspectionStatus.Attached when snapshot.Fields.Count == 0 => "Attached" + Separator + "no fields configured",
            MemoryInspectionStatus.Attached => $"Attached{Separator}{snapshot.ValidFieldCount}/{snapshot.Fields.Count} fields valid",
            MemoryInspectionStatus.AccessDenied => "Access denied",
            MemoryInspectionStatus.Unsupported => "Unsupported",
            MemoryInspectionStatus.Error => $"Error: {snapshot.Detail}",
            _ => snapshot.Status.ToString(),
        };
    }

    public static string FormatGameState(GameState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (state.Sequence == 0)
        {
            return CheckingText;
        }

        var parts = new List<string> { state.Status.ToString() };
        if (state.Player.Hp is { } hp)
        {
            // Screen analysis supplies percentages (a maximum of 100): show them as such, with their source.
            parts.Add(state.ValueSources.Hp == GameDataSourceKind.ScreenAnalysis
                ? $"HP {hp} % (screen)"
                : state.Player.MaxHp is { } maxHp ? $"HP {hp}/{maxHp}" : $"HP {hp}");
        }

        if (state.ValueSources.Position == GameDataSourceKind.PlayerRelative)
        {
            parts.Add("screen-only position");
        }

        if (state.Monsters.Count > 0)
        {
            parts.Add($"{state.Monsters.Count(m => m.IsAlive)} monster(s)");
        }

        if (state.Issues.Count > 0)
        {
            parts.Add($"{state.Issues.Count} issue(s)");
        }

        return string.Join(Separator, parts);
    }

    /// <summary>The screen-analysis provider's status as listed in the game state (its reading, or why it has none).</summary>
    public static string FormatScreenAnalysis(GameState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var provider = state.Providers.FirstOrDefault(p => p.Kind == GameDataSourceKind.ScreenAnalysis);
        var text = provider is null
            ? (state.Sequence == 0 ? CheckingText : "Not available")
            : provider.Detail ?? (provider.IsAvailable ? "Reading" : "Unavailable");
        return state.Verification.Overall switch
        {
            VerificationStatus.Verified => text + Separator + "memory verified",
            VerificationStatus.Mismatch => text + Separator + "mismatch with memory: " + string.Join(", ",
                new[] { ("HP", state.Verification.Hp), ("MP", state.Verification.Mp), ("alive", state.Verification.Alive) }
                    .Where(f => f.Item2.Status == VerificationStatus.Mismatch)
                    .Select(f => $"{f.Item1} ({f.Item2.Detail})")),
            _ => text,
        };
    }

    public static string FormatTracking(TrackingSnapshot tracking)
    {
        ArgumentNullException.ThrowIfNull(tracking);

        if (tracking.Monsters.Count == 0)
        {
            return tracking.Sequence == 0 ? DashboardViewModel.NotAvailableText : "None";
        }

        var fromState = tracking.Monsters.Count(m => m.Sources.HasFlag(TrackSources.GameState));
        var visual = tracking.Monsters.Count(m => m.Sources.HasFlag(TrackSources.Visual));
        return $"{tracking.Monsters.Count} tracked{Separator}{fromState} game state{Separator}{visual} visual";
    }

    public static string FormatDetection(DetectionSnapshot detection)
    {
        ArgumentNullException.ThrowIfNull(detection);

        return detection.Status switch
        {
            DetectionStatus.Unknown => "Detection: " + CheckingText,
            DetectionStatus.Ok => $"Detection: {detection.Detections.Count} found in {detection.ProcessingTime.TotalMilliseconds:N0} ms (frame {detection.FrameNumber})"
                + (detection.Detail is null ? string.Empty : Environment.NewLine + detection.Detail),
            _ => $"Detection: {detection.Status}. {detection.Detail}",
        };
    }

    public static string FormatAutomation(AutomationSnapshot automation)
    {
        ArgumentNullException.ThrowIfNull(automation);

        return automation.Status switch
        {
            AutomationStatus.Executing when automation.LastInput is { } input => $"Executing{Separator}{input}",
            AutomationStatus.WaitingForWindow => "Waiting for the game window",
            AutomationStatus.Faulted => "Input blocked",
            _ => automation.Status.ToString(),
        } + (automation.InputsSent > 0 ? $"{Separator}{automation.InputsSent} input(s)" : string.Empty);
    }

    public static string FormatHunting(HuntingSnapshot hunting)
    {
        ArgumentNullException.ThrowIfNull(hunting);

        return hunting.State switch
        {
            HuntingState.Paused => $"Paused (was {hunting.ResumeState})",
            HuntingState.Error => $"Error ({hunting.ErrorKind}): {hunting.Reason}",
            HuntingState.Stopped when hunting.Reason.StartsWith("Stopped:", StringComparison.Ordinal) => hunting.Reason,
            _ => hunting.State.ToString(),
        };
    }

    public static string FormatHuntingTarget(HuntingSnapshot hunting)
    {
        ArgumentNullException.ThrowIfNull(hunting);

        var action = hunting.LastCommand is { Kind: HuntingCommandKind.Execute } command ? command.Action.ToString() : "Halt";
        return hunting.Target is { } target
            ? $"{target.Name ?? "Monster"} #{target.TrackId}{Separator}{action}"
            : action;
    }

    /// <summary>"+3 probable (≈15 estimated) · 2 lost · 4 abandoned": probable kills are never added to the confirmed count.</summary>
    public static string FormatKillDetail(HuntingStatistics statistics)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        var parts = new List<string>(3);
        if (statistics.ProbableKills > 0)
        {
            parts.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"+{statistics.ProbableKills} probable (≈{statistics.EstimatedKills} estimated)"));
        }

        if (statistics.TargetsLost > 0)
        {
            parts.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{statistics.TargetsLost} lost"));
        }

        if (statistics.TargetsAbandoned > 0)
        {
            parts.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{statistics.TargetsAbandoned} abandoned"));
        }

        return string.Join(" · ", parts);
    }

    public static string FormatDuration(TimeSpan duration) =>
        duration.ToString(duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Short recommendation for the "Current target" row (advisory until the Hunting Engine exists).</summary>
    public static string FormatDecision(DecisionSnapshot decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        if (decision.Result is not { } result)
        {
            return DashboardViewModel.NotAvailableText;
        }

        if (result.Target is { } target)
        {
            var distance = result.TargetDistance is { } d ? d.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : "?";
            return $"{target.Name ?? "Monster"} #{target.TrackId}{Separator}{distance} tiles{Separator}{result.Action} (advisory)";
        }

        return $"{result.Action} (advisory)";
    }

    /// <summary>Reason plus the top candidates, for the tooltip.</summary>
    public static string? FormatDecisionDetail(DecisionSnapshot decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.Result is not { } result)
        {
            return null;
        }

        var lines = new List<string> { result.Reason };
        lines.AddRange(result.Candidates
            .OrderByDescending(c => c.IsEligible)
            .ThenByDescending(c => c.Score)
            .Take(8)
            .Select(c => c.IsEligible
                ? $"  #{c.TrackId} {c.Name}: score {c.Score:0.##}, {c.Distance:0.#} tiles"
                : $"  #{c.TrackId} {c.Name}: rejected ({c.RejectionReason})"));
        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatRunningProcess(GameProcessInfo process)
    {
        var bitness = process.Bitness switch
        {
            ProcessBitness.Bit32 => "32-bit",
            ProcessBitness.Bit64 => "64-bit",
            _ => "bitness unknown",
        };

        var text = $"{process.ProcessName}{Separator}PID {process.ProcessId}{Separator}{bitness}";
        return process.IsInformationRestricted ? text + Separator + "limited access" : text;
    }

    private static string FormatAvailableWindow(GameWindowInfo window)
    {
        var parts = new List<string>
        {
            window.State == GameWindowState.Minimized
                ? "Minimized"
                : $"{window.ClientBounds.Width}×{window.ClientBounds.Height} at ({window.ClientBounds.X}, {window.ClientBounds.Y})",
        };

        if (window.IsForeground)
        {
            parts.Add("active");
        }

        if (!window.IsResponding)
        {
            parts.Add("not responding");
        }

        return string.Join(Separator, parts);
    }
}
