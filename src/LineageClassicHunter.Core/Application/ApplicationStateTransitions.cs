using LineageClassicHunter.Abstractions.Application;

namespace LineageClassicHunter.Core.Application;

/// <summary>
/// The complete set of permitted <see cref="ApplicationState"/> transitions.
/// </summary>
/// <remarks>
/// <code>
/// Created  -> Starting | Stopping
/// Starting -> Running  | Stopping (cancelled) | Faulted (failed)
/// Running  -> Stopping
/// Faulted  -> Stopping
/// Stopping -> Stopped
/// Stopped  -> (terminal)
/// </code>
/// </remarks>
public static class ApplicationStateTransitions
{
    public static bool IsValid(ApplicationState from, ApplicationState to) => (from, to) switch
    {
        (ApplicationState.Created, ApplicationState.Starting) => true,
        (ApplicationState.Created, ApplicationState.Stopping) => true,
        (ApplicationState.Starting, ApplicationState.Running) => true,
        (ApplicationState.Starting, ApplicationState.Stopping) => true,
        (ApplicationState.Starting, ApplicationState.Faulted) => true,
        (ApplicationState.Running, ApplicationState.Stopping) => true,
        (ApplicationState.Faulted, ApplicationState.Stopping) => true,
        (ApplicationState.Stopping, ApplicationState.Stopped) => true,
        _ => false,
    };
}
