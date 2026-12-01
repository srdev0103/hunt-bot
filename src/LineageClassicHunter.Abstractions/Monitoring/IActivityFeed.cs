namespace LineageClassicHunter.Abstractions.Monitoring;

/// <summary>
/// Read side of the activity log: a bounded, in-memory list of recent activity
/// that UI components can display without depending on the logging implementation.
/// </summary>
public interface IActivityFeed
{
    /// <summary>Maximum number of entries retained.</summary>
    int Capacity { get; }

    /// <summary>Returns a snapshot of retained entries, oldest first.</summary>
    IReadOnlyList<ActivityEntry> GetRecent();

    /// <summary>Raised after an entry is added. May be raised on any thread.</summary>
    event EventHandler<ActivityEntry>? EntryAdded;
}
