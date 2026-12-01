namespace LineageClassicHunter.Abstractions.Application;

/// <summary>
/// Lifecycle state of the application as a whole (not the hunting state).
/// </summary>
public enum ApplicationState
{
    /// <summary>Services are composed but the application has not been started.</summary>
    Created = 0,

    /// <summary>Registered modules are being initialized.</summary>
    Starting,

    /// <summary>All registered modules initialized successfully.</summary>
    Running,

    /// <summary>Registered modules are being shut down.</summary>
    Stopping,

    /// <summary>The application has shut down. Terminal state.</summary>
    Stopped,

    /// <summary>Startup failed. Only <see cref="IApplicationManager.StopAsync"/> is permitted.</summary>
    Faulted,
}
