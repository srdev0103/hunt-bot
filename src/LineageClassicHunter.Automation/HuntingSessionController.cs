using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Hunting;

namespace LineageClassicHunter.Automation;

/// <summary>
/// Default <see cref="IHuntingSessionController"/>: the single entry point for the UI's Start / Pause / Resume / Stop.
/// The Hunting Engine owns the lifecycle; this controller makes sure input stops at once on Pause and Stop.
/// </summary>
internal sealed class HuntingSessionController(IHuntingEngine hunting, AutomationEngine automation) : IHuntingSessionController
{
    public HuntingCommandResult Start()
    {
        var result = hunting.Start();
        return result.Accepted && !automation.IsEnabled
            ? result with { Message = result.Message + " (automation is disabled: no input will be sent)" }
            : result;
    }

    public HuntingCommandResult Pause()
    {
        var result = hunting.Pause();
        if (result.Accepted)
        {
            automation.Halt("Paused."); // Belt and braces: the hunting Halt command does the same.
        }

        return result;
    }

    public HuntingCommandResult Resume() => hunting.Resume();

    public async Task<HuntingCommandResult> StopAsync(CancellationToken cancellationToken = default)
    {
        var result = await hunting.StopAsync(cancellationToken).ConfigureAwait(false);
        automation.Halt("Stopped.");
        return result;
    }
}
