using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.GameStateProvider.Providers;

/// <summary>
/// Process-based provider: turns Windows Integration status (<see cref="IProcessMonitor"/>,
/// <see cref="IWindowTracker"/>) into <see cref="ClientState"/>.
/// </summary>
internal sealed class ProcessDataProvider : IProcessDataProvider
{
    public const int DefaultPriority = 100;

    private readonly IProcessMonitor _processMonitor;
    private readonly IWindowTracker _windowTracker;

    public ProcessDataProvider(IProcessMonitor processMonitor, IWindowTracker windowTracker)
    {
        ArgumentNullException.ThrowIfNull(processMonitor);
        ArgumentNullException.ThrowIfNull(windowTracker);
        _processMonitor = processMonitor;
        _windowTracker = windowTracker;
    }

    public string Name => "Windows Integration";

    public GameDataSourceKind Kind => GameDataSourceKind.Process;

    public int Priority => DefaultPriority;

    public GameStateContribution Collect()
    {
        var process = _processMonitor.Current;
        if (process.Status != GameProcessStatus.Running || process.Process is null)
        {
            return new GameStateContribution(
                Name, Kind, false, ClientState.NotRunning, null, null, [], process.Detail ?? $"Game process: {process.Status}.");
        }

        var issues = new List<StateValidationIssue>();
        var info = process.Process;
        if (info.IsInformationRestricted)
        {
            issues.Add(new StateValidationIssue(ValidationSeverity.Warning, "Process", $"Process information is restricted: {info.RestrictionReason}"));
        }

        var window = _windowTracker.Current;
        var gameWindow = window.Status == GameWindowStatus.Available ? window.Window : null;
        if (gameWindow is null)
        {
            issues.Add(new StateValidationIssue(ValidationSeverity.Warning, "Window", window.Detail ?? $"Game window: {window.Status}."));
        }
        else if (!gameWindow.IsResponding)
        {
            issues.Add(new StateValidationIssue(ValidationSeverity.Warning, "Window", "The game window is not responding."));
        }

        var client = new ClientState(
            IsProcessRunning: true,
            ProcessId: info.ProcessId,
            Bitness: info.Bitness,
            IsWindowAvailable: gameWindow is not null,
            ClientArea: gameWindow?.ClientBounds,
            IsForeground: gameWindow?.IsForeground ?? false,
            IsMinimized: gameWindow?.State == GameWindowState.Minimized,
            IsResponding: gameWindow?.IsResponding ?? false);

        return new GameStateContribution(Name, Kind, true, client, null, null, issues, null);
    }
}
