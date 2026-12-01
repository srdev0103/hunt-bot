namespace LineageClassicHunter.Abstractions.Monitoring;

/// <summary>Severity of an <see cref="ActivityEntry"/>.</summary>
public enum ActivityLevel
{
    Verbose = 0,
    Debug,
    Information,
    Warning,
    Error,
    Fatal,
}

/// <summary>
/// One user-visible activity record (for the dashboard's Recent Activity Log).
/// </summary>
/// <param name="Timestamp">When the activity occurred.</param>
/// <param name="Level">Severity.</param>
/// <param name="Source">Short name of the component that produced the entry.</param>
/// <param name="Message">Rendered message text.</param>
public sealed record ActivityEntry(DateTimeOffset Timestamp, ActivityLevel Level, string Source, string Message);
