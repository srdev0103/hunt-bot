using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.WindowsIntegration.Configuration;
using LineageClassicHunter.WindowsIntegration.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.WindowsIntegration;

/// <summary>
/// Default <see cref="IProcessMonitor"/>. Each <see cref="Refresh"/> re-enumerates processes by the configured
/// names, so start, exit, restart and process ID reuse are detected deterministically on every poll.
/// </summary>
internal sealed partial class ProcessMonitor : IProcessMonitor
{
    private readonly INativeProcessApi _api;
    private readonly ILogger<ProcessMonitor> _logger;
    private readonly IReadOnlyList<string> _processNames;
    private readonly Lock _sync = new();
    private GameProcessSnapshot _current = GameProcessSnapshot.Initial;
    private GameProcessInfo? _selected;

    public ProcessMonitor(INativeProcessApi api, IOptions<WindowsIntegrationSettings> settings, ILogger<ProcessMonitor> logger)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        _api = api;
        _logger = logger;
        _processNames = settings.Value.GetNormalizedProcessNames();
    }

    public GameProcessSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event EventHandler<GameProcessChangedEventArgs>? Changed;

    public GameProcessSnapshot Refresh()
    {
        GameProcessSnapshot previous;
        GameProcessSnapshot next;
        lock (_sync)
        {
            previous = _current;
            next = Evaluate(previous);
            _current = next;
        }

        Publish(previous, next);
        return next;
    }

    public bool SelectProcess(int processId)
    {
        GameProcessSnapshot previous;
        GameProcessSnapshot next;
        lock (_sync)
        {
            var match = _current.Candidates.FirstOrDefault(c => c.ProcessId == processId);
            if (match is null)
            {
                return false;
            }

            _selected = match;
            previous = _current;
            next = new GameProcessSnapshot(GameProcessStatus.Running, match, _current.Candidates, null);
            _current = next;
        }

        LogProcessSelected(processId);
        Publish(previous, next);
        return true;
    }

    public void ClearSelection()
    {
        lock (_sync)
        {
            _selected = null;
        }

        Refresh();
    }

    private GameProcessSnapshot Evaluate(GameProcessSnapshot previous)
    {
        if (_processNames.Count == 0)
        {
            _selected = null;
            return new GameProcessSnapshot(
                GameProcessStatus.NotConfigured,
                null,
                [],
                $"No game process name is configured ({WindowsIntegrationSettings.SectionName}:{nameof(WindowsIntegrationSettings.GameProcessNames)}).");
        }

        try
        {
            return SelectFrom(FindCandidates());
        }
        catch (Exception ex)
        {
            // Keep monitoring alive: report the failure as a status and retry on the next poll.
            if (previous.Status != GameProcessStatus.Error)
            {
                LogRefreshFailed(ex);
            }

            _selected = null;
            return new GameProcessSnapshot(GameProcessStatus.Error, null, [], ex.Message);
        }
    }

    private List<GameProcessInfo> FindCandidates()
    {
        var seen = new HashSet<int>();
        var candidates = new List<GameProcessInfo>();

        foreach (var name in _processNames)
        {
            foreach (var entry in _api.GetProcessesByName(name))
            {
                if (!seen.Add(entry.ProcessId))
                {
                    continue;
                }

                var details = _api.QueryDetails(entry.ProcessId);
                if (details is null)
                {
                    continue; // Exited during enumeration.
                }

                candidates.Add(new GameProcessInfo(
                    entry.ProcessId,
                    entry.ProcessName,
                    entry.SessionId,
                    details.StartTime,
                    details.ExecutablePath,
                    details.Bitness,
                    details.IsRestricted,
                    details.RestrictionReason));
            }
        }

        // Deterministic order: oldest first; unknown start times last; then by process ID.
        return
        [
            .. candidates
                .OrderBy(c => c.StartTime is null)
                .ThenBy(c => c.StartTime)
                .ThenBy(c => c.ProcessId),
        ];
    }

    private GameProcessSnapshot SelectFrom(List<GameProcessInfo> candidates)
    {
        if (candidates.Count == 0)
        {
            _selected = null;
            return new GameProcessSnapshot(GameProcessStatus.NotRunning, null, [], "No matching game process is running.");
        }

        if (_selected is not null)
        {
            // Keep the selection only while the same process instance (ID + start time) is still running.
            _selected = candidates.FirstOrDefault(c => c.IsSameProcess(_selected));
        }

        if (_selected is null && candidates.Count == 1)
        {
            _selected = candidates[0];
        }

        return _selected is not null
            ? new GameProcessSnapshot(GameProcessStatus.Running, _selected, candidates, null)
            : new GameProcessSnapshot(
                GameProcessStatus.SelectionRequired,
                null,
                candidates,
                $"{candidates.Count} matching game processes are running; one must be selected.");
    }

    private void Publish(GameProcessSnapshot previous, GameProcessSnapshot next)
    {
        if (previous.Equals(next))
        {
            return;
        }

        LogChange(previous, next);

        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        var args = new GameProcessChangedEventArgs(previous, next);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<GameProcessChangedEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                LogSubscriberFailed(ex);
            }
        }
    }

    private void LogChange(GameProcessSnapshot previous, GameProcessSnapshot next)
    {
        var sameProcess = previous.Process is not null && next.Process is not null && previous.Process.IsSameProcess(next.Process);
        if (previous.Status != next.Status || !sameProcess)
        {
            LogStatusChanged(previous.Status.ToString(), next.Status.ToString(), Describe(next));
        }

        if (next.Process is { IsInformationRestricted: true } restricted && !sameProcess)
        {
            LogInformationRestricted(restricted.ProcessId, restricted.RestrictionReason ?? "unknown reason");
        }
    }

    private static string Describe(GameProcessSnapshot snapshot) => snapshot.Status switch
    {
        GameProcessStatus.Running when snapshot.Process is { } p =>
            $"{p.ProcessName} (PID {p.ProcessId}, {p.Bitness})",
        GameProcessStatus.SelectionRequired =>
            $"candidates PID {string.Join(", ", snapshot.Candidates.Select(c => c.ProcessId))}",
        _ => snapshot.Detail ?? string.Empty,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Game process {Previous} -> {Current}: {Description}")]
    private partial void LogStatusChanged(string previous, string current, string description);

    [LoggerMessage(Level = LogLevel.Information, Message = "Game process {ProcessId} selected")]
    private partial void LogProcessSelected(int processId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Game process {ProcessId}: information restricted ({Reason})")]
    private partial void LogInformationRestricted(int processId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Game process identification failed")]
    private partial void LogRefreshFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A game process status subscriber threw an exception")]
    private partial void LogSubscriberFailed(Exception exception);
}
