namespace LineageClassicHunter.Abstractions.Monitoring;

/// <summary>One warning or error from the application log.</summary>
/// <param name="Timestamp">When it was logged.</param>
/// <param name="Level">Warning, Error or Fatal.</param>
/// <param name="Source">Short name of the component that logged it.</param>
/// <param name="Message">Rendered message.</param>
/// <param name="ExceptionType">Exception type name, if an exception was attached.</param>
/// <param name="ExceptionMessage">Exception message, if an exception was attached.</param>
public sealed record ErrorEntry(
    DateTimeOffset Timestamp,
    ActivityLevel Level,
    string Source,
    string Message,
    string? ExceptionType,
    string? ExceptionMessage);

/// <summary>Counts and recent entries of warnings and errors since start (or the last <see cref="IErrorLog.Clear"/>).</summary>
/// <param name="Warnings">Warnings logged.</param>
/// <param name="Errors">Errors logged.</param>
/// <param name="Fatal">Fatal (critical) errors logged.</param>
/// <param name="BySource">Warning-or-worse count per source.</param>
/// <param name="Recent">The most recent entries, oldest first.</param>
/// <param name="FirstAt">First entry time.</param>
/// <param name="LastAt">Last entry time.</param>
public sealed record ErrorLogSnapshot(
    int Warnings,
    int Errors,
    int Fatal,
    IReadOnlyDictionary<string, int> BySource,
    IReadOnlyList<ErrorEntry> Recent,
    DateTimeOffset? FirstAt,
    DateTimeOffset? LastAt)
{
    public static ErrorLogSnapshot Empty { get; } = new(0, 0, 0, new Dictionary<string, int>(), [], null, null);

    public int Total => Warnings + Errors + Fatal;
}

/// <summary>
/// Module 10 (Logging &amp; Monitoring), Error Logger: collects every warning and error the application logs, from any
/// module, with counts per source and the recent entries (for runtime monitoring and diagnostics).
/// </summary>
public interface IErrorLog
{
    ErrorLogSnapshot Current { get; }

    /// <summary>Raised after a warning or error is collected (or after <see cref="Clear"/>). May be raised on any thread.</summary>
    event EventHandler? Changed;

    /// <summary>Resets the counts and recent entries (the log file is not affected).</summary>
    void Clear();
}
