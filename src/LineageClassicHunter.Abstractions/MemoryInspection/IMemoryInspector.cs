namespace LineageClassicHunter.Abstractions.MemoryInspection;

/// <summary>
/// Module 3 (Memory Inspection): live, read-only game-state data acquisition from the game process selected by
/// <c>IProcessMonitor</c>. Each refresh reads the configured fields (pointer paths and types) and validates them.
/// </summary>
/// <remarks>
/// Independent of the Game State Provider and of OpenCV. If the OS denies read access, the status is
/// <see cref="MemoryInspectionStatus.AccessDenied"/>; access is never forced.
/// </remarks>
public interface IMemoryInspector
{
    MemoryInspectionSnapshot Current { get; }

    /// <summary>Raised when the snapshot (status or any field value) changes. May be raised on any thread.</summary>
    event EventHandler<MemoryInspectionChangedEventArgs>? Changed;

    /// <summary>Attaches/detaches as needed and reads all fields now. Thread-safe; never throws for OS errors.</summary>
    MemoryInspectionSnapshot Refresh();
}
