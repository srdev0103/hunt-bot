namespace LineageClassicHunter.Abstractions.Application;

/// <summary>
/// Owns the application lifecycle: starts and shuts down every registered
/// <see cref="IApplicationModule"/> in a controlled, validated order.
/// </summary>
public interface IApplicationManager
{
    /// <summary>Current lifecycle state.</summary>
    ApplicationState State { get; }

    /// <summary>The error that caused the last transition to <see cref="ApplicationState.Faulted"/>, if any.</summary>
    Exception? LastError { get; }

    /// <summary>Raised after every state change. May be raised on any thread.</summary>
    event EventHandler<ApplicationStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// Initializes all registered modules in ascending <see cref="IApplicationModule.Order"/>.
    /// Valid only from <see cref="ApplicationState.Created"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The current state does not permit starting.</exception>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Shuts down all initialized modules in reverse order. Idempotent: calling it when
    /// the application is already <see cref="ApplicationState.Stopped"/> does nothing.
    /// </summary>
    Task StopAsync(CancellationToken cancellationToken = default);
}
