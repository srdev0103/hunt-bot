namespace LineageClassicHunter.Abstractions.Application;

/// <summary>
/// A unit with its own startup and shutdown work, coordinated by <see cref="IApplicationManager"/>.
/// Each functional module (Windows Integration, Memory Inspection, ...) registers an
/// implementation when it needs lifecycle participation.
/// </summary>
public interface IApplicationModule
{
    /// <summary>Human-readable module name used in logs and diagnostics.</summary>
    string Name { get; }

    /// <summary>Startup order. Lower values start first and shut down last.</summary>
    int Order { get; }

    /// <summary>Acquire resources and prepare the module for use.</summary>
    Task InitializeAsync(CancellationToken cancellationToken);

    /// <summary>Release resources. Must not throw for an already shut-down module.</summary>
    Task ShutdownAsync(CancellationToken cancellationToken);
}
