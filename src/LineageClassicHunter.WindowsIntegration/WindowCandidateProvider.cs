using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.WindowsIntegration.Native;
using Microsoft.Extensions.Logging;

namespace LineageClassicHunter.WindowsIntegration;

/// <summary>
/// Default <see cref="IWindowCandidateProvider"/>. Applies the same window rules as <see cref="WindowTracker"/>
/// (visible, unowned, not a tool window) and additionally requires a title and a non-empty area.
/// </summary>
internal sealed partial class WindowCandidateProvider : IWindowCandidateProvider
{
    private readonly INativeWindowApi _windowApi;
    private readonly INativeProcessApi _processApi;
    private readonly ILogger<WindowCandidateProvider> _logger;
    private readonly int _ownProcessId;

    public WindowCandidateProvider(INativeWindowApi windowApi, INativeProcessApi processApi, ILogger<WindowCandidateProvider> logger)
        : this(windowApi, processApi, logger, Environment.ProcessId)
    {
    }

    internal WindowCandidateProvider(INativeWindowApi windowApi, INativeProcessApi processApi, ILogger<WindowCandidateProvider> logger, int ownProcessId)
    {
        ArgumentNullException.ThrowIfNull(windowApi);
        ArgumentNullException.ThrowIfNull(processApi);
        ArgumentNullException.ThrowIfNull(logger);

        _windowApi = windowApi;
        _processApi = processApi;
        _logger = logger;
        _ownProcessId = ownProcessId;
    }

    public IReadOnlyList<WindowCandidate> GetCandidates()
    {
        try
        {
            var names = new Dictionary<int, string?>();
            var candidates = new List<WindowCandidate>();
            foreach (var handle in _windowApi.GetAllTopLevelWindows())
            {
                if (_windowApi.GetWindowInfo(handle) is not { } window || !IsCandidate(window))
                {
                    continue;
                }

                if (!names.TryGetValue(window.ProcessId, out var name))
                {
                    name = _processApi.GetProcessName(window.ProcessId);
                    names[window.ProcessId] = name;
                }

                if (!string.IsNullOrEmpty(name))
                {
                    candidates.Add(new WindowCandidate(window.ProcessId, name, window.Title, window.ClassName));
                }
            }

            return [.. candidates
                .OrderBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(c => c.ProcessId)];
        }
        catch (Exception ex)
        {
            LogEnumerationFailed(ex);
            return [];
        }
    }

    private bool IsCandidate(NativeWindowInfo window) =>
        window.ProcessId != _ownProcessId
        && window.IsVisible
        && !window.HasOwner
        && !window.IsToolWindow
        && !string.IsNullOrWhiteSpace(window.Title)
        && window.WindowBounds.Width > 0
        && window.WindowBounds.Height > 0;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Listing candidate game windows failed")]
    private partial void LogEnumerationFailed(Exception exception);
}
