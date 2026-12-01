namespace LineageClassicHunter.Abstractions.WindowsIntegration;

/// <summary>Pointer width of a process. Relevant to later memory inspection.</summary>
public enum ProcessBitness
{
    Unknown = 0,
    Bit32,
    Bit64,
}

/// <summary>Status of game process identification.</summary>
public enum GameProcessStatus
{
    /// <summary>Not checked yet.</summary>
    Unknown = 0,

    /// <summary>No game process name is configured.</summary>
    NotConfigured,

    /// <summary>No process matching the configured names is running.</summary>
    NotRunning,

    /// <summary>Several matching processes are running and none is selected.</summary>
    SelectionRequired,

    /// <summary>A game process is identified and selected.</summary>
    Running,

    /// <summary>Process identification failed; see <see cref="GameProcessSnapshot.Detail"/>.</summary>
    Error,
}

/// <summary>
/// Information about one game process, obtained with the minimum query access right
/// (<c>PROCESS_QUERY_LIMITED_INFORMATION</c>).
/// </summary>
/// <param name="ProcessId">Process ID.</param>
/// <param name="ProcessName">Process name without extension.</param>
/// <param name="SessionId">Windows session ID.</param>
/// <param name="StartTime">Process creation time; <c>null</c> when access is restricted.</param>
/// <param name="ExecutablePath">Full image path; <c>null</c> when access is restricted.</param>
/// <param name="Bitness">32/64-bit; <see cref="ProcessBitness.Unknown"/> when access is restricted.</param>
/// <param name="IsInformationRestricted">The operating system denied the query; details are incomplete.</param>
/// <param name="RestrictionReason">Why information is restricted, if it is.</param>
public sealed record GameProcessInfo(
    int ProcessId,
    string ProcessName,
    int SessionId,
    DateTimeOffset? StartTime,
    string? ExecutablePath,
    ProcessBitness Bitness,
    bool IsInformationRestricted,
    string? RestrictionReason)
{
    /// <summary>
    /// True when both records describe the same process instance. The start time is compared
    /// as well as the ID because Windows reuses process IDs.
    /// </summary>
    public bool IsSameProcess(GameProcessInfo other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return ProcessId == other.ProcessId && StartTime == other.StartTime;
    }
}

/// <summary>Immutable view of the current game process identification result.</summary>
/// <param name="Status">Identification status.</param>
/// <param name="Process">The selected game process when <paramref name="Status"/> is <see cref="GameProcessStatus.Running"/>.</param>
/// <param name="Candidates">All matching processes, ordered by start time then ID.</param>
/// <param name="Detail">Human-readable explanation for non-running states.</param>
public sealed record GameProcessSnapshot(
    GameProcessStatus Status,
    GameProcessInfo? Process,
    IReadOnlyList<GameProcessInfo> Candidates,
    string? Detail)
{
    public static GameProcessSnapshot Initial { get; } = new(GameProcessStatus.Unknown, null, [], null);

    public bool Equals(GameProcessSnapshot? other) =>
        other is not null
        && Status == other.Status
        && Equals(Process, other.Process)
        && Detail == other.Detail
        && Candidates.SequenceEqual(other.Candidates);

    public override int GetHashCode() => HashCode.Combine(Status, Process, Detail, Candidates.Count);
}

/// <summary>Raised when the <see cref="GameProcessSnapshot"/> changes.</summary>
public sealed class GameProcessChangedEventArgs(GameProcessSnapshot previous, GameProcessSnapshot current) : EventArgs
{
    public GameProcessSnapshot Previous { get; } = previous;

    public GameProcessSnapshot Current { get; } = current;
}
