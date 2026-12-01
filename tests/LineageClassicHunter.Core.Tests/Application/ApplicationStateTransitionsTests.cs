using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Core.Application;

namespace LineageClassicHunter.Core.Tests.Application;

public sealed class ApplicationStateTransitionsTests
{
    private static readonly HashSet<(ApplicationState, ApplicationState)> Expected =
    [
        (ApplicationState.Created, ApplicationState.Starting),
        (ApplicationState.Created, ApplicationState.Stopping),
        (ApplicationState.Starting, ApplicationState.Running),
        (ApplicationState.Starting, ApplicationState.Stopping),
        (ApplicationState.Starting, ApplicationState.Faulted),
        (ApplicationState.Running, ApplicationState.Stopping),
        (ApplicationState.Faulted, ApplicationState.Stopping),
        (ApplicationState.Stopping, ApplicationState.Stopped),
    ];

    [Fact]
    public void IsValid_AllowsExactlyTheDocumentedTransitions()
    {
        foreach (var from in Enum.GetValues<ApplicationState>())
        {
            foreach (var to in Enum.GetValues<ApplicationState>())
            {
                Assert.True(
                    Expected.Contains((from, to)) == ApplicationStateTransitions.IsValid(from, to),
                    $"Unexpected result for {from} -> {to}");
            }
        }
    }

    [Fact]
    public void Stopped_IsTerminal()
    {
        Assert.DoesNotContain(Enum.GetValues<ApplicationState>(), to => ApplicationStateTransitions.IsValid(ApplicationState.Stopped, to));
    }
}
