namespace LineageClassicHunter.App.Threading;

/// <summary>
/// Marshals work onto the UI thread. Abstracted so view models are testable without WPF.
/// </summary>
public interface IUiDispatcher
{
    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread: immediately when already on it,
    /// otherwise queued asynchronously (never blocks the calling thread).
    /// </summary>
    void Post(Action action);
}
