namespace LineageClassicHunter.Abstractions.Application;

/// <summary>
/// Describes a change of <see cref="ApplicationState"/>.
/// </summary>
public sealed class ApplicationStateChangedEventArgs : EventArgs
{
    public ApplicationStateChangedEventArgs(ApplicationState previous, ApplicationState current, Exception? error = null)
    {
        Previous = previous;
        Current = current;
        Error = error;
    }

    public ApplicationState Previous { get; }

    public ApplicationState Current { get; }

    /// <summary>The error that caused the transition, when <see cref="Current"/> is <see cref="ApplicationState.Faulted"/>.</summary>
    public Exception? Error { get; }
}
