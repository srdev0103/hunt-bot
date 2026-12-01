using LineageClassicHunter.Abstractions.WindowsIntegration;

namespace LineageClassicHunter.WindowsIntegration.Native;

/// <summary>A process found by name.</summary>
internal sealed record NativeProcessEntry(int ProcessId, string ProcessName, int SessionId);

/// <summary>Details read with <c>PROCESS_QUERY_LIMITED_INFORMATION</c>.</summary>
internal sealed record NativeProcessDetails(
    DateTimeOffset? StartTime,
    string? ExecutablePath,
    ProcessBitness Bitness,
    bool IsRestricted,
    string? RestrictionReason)
{
    public static NativeProcessDetails Restricted(string reason) => new(null, null, ProcessBitness.Unknown, true, reason);
}

/// <summary>Thin, mockable wrapper over the Windows Process API.</summary>
internal interface INativeProcessApi
{
    /// <summary>Running processes whose name (without extension) matches, case-insensitively.</summary>
    IReadOnlyList<NativeProcessEntry> GetProcessesByName(string processName);

    /// <summary>
    /// Queries limited details. Returns <c>null</c> when the process no longer exists, and
    /// <see cref="NativeProcessDetails.Restricted"/> when the OS denies the query.
    /// </summary>
    NativeProcessDetails? QueryDetails(int processId);

    /// <summary>
    /// The process name (without extension), or <c>null</c> when the process no longer exists.
    /// Uses the system process list, so it works without opening the process.
    /// </summary>
    string? GetProcessName(int processId);
}
