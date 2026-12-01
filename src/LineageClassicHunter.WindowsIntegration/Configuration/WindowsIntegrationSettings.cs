namespace LineageClassicHunter.WindowsIntegration.Configuration;

/// <summary>
/// Settings bound from the <c>WindowsIntegration</c> configuration section.
/// </summary>
public sealed class WindowsIntegrationSettings
{
    public const string SectionName = "WindowsIntegration";

    public const int MinPollingIntervalMilliseconds = 100;

    public const int MaxPollingIntervalMilliseconds = 60_000;

    private const string ExecutableExtension = ".exe";

    /// <summary>How often process and window status are refreshed.</summary>
    public int PollingIntervalMilliseconds { get; set; } = 1000;

    /// <summary>
    /// Game process names (for example <c>"GameClient"</c> or <c>"GameClient.exe"</c>). Matching is case-insensitive.
    /// Empty means "not configured".
    /// </summary>
    public List<string> GameProcessNames { get; set; } = [];

    /// <summary>Optional exact (case-insensitive) Win32 class name of the game window.</summary>
    public string? WindowClassName { get; set; }

    /// <summary>Optional case-insensitive substring that the game window title must contain.</summary>
    public string? WindowTitleContains { get; set; }

    public TimeSpan PollingInterval => TimeSpan.FromMilliseconds(PollingIntervalMilliseconds);

    /// <summary>Process names trimmed, without a trailing ".exe", de-duplicated case-insensitively.</summary>
    public IReadOnlyList<string> GetNormalizedProcessNames() =>
    [
        .. GameProcessNames
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Trim())
            .Select(n => n.EndsWith(ExecutableExtension, StringComparison.OrdinalIgnoreCase) ? n[..^ExecutableExtension.Length] : n)
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];
}
