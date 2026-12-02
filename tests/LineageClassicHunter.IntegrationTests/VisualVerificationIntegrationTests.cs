using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.IntegrationTests.Harness;
using Microsoft.Extensions.DependencyInjection;

namespace LineageClassicHunter.IntegrationTests;

/// <summary>
/// Visual state verification through the real container (correction C8): memory read by Memory Inspection is compared
/// with the HP bar read by the Screen Analysis, and a persistent disagreement (a wrong memory offset) is reported.
/// </summary>
public sealed class VisualVerificationIntegrationTests
{
    [Fact]
    public async Task AWrongMemoryOffset_IsCaughtByTheScreen_ReportedEverywhere_AndClearsWhenFixed()
    {
        await using var host = HunterHost.Create(
            new Dictionary<string, string?> { ["GameState:VisualVerification:ConsecutiveMismatches"] = "3" },
            exposure: WorldExposure.Memory | WorldExposure.Screen | WorldExposure.ScreenHpBar);
        var activity = host.Services.GetRequiredService<IActivityLogger>();
        var runtime = host.Services.GetRequiredService<IRuntimeStatusMonitor>();
        await host.StartAsync();

        await HunterHost.WaitUntil(() => host.GameState.Current.Verification.Hp.Status == VerificationStatus.Verified, "memory and screen agree");

        host.World.SetPlayerHp(300);            // The screen shows 30 %...
        host.Memory!.SimulateWrongHpOffset(950); // ...memory reads a plausible but wrong 95 %.

        await HunterHost.WaitUntil(() => host.GameState.Current.Verification.Hp.Status == VerificationStatus.Mismatch, "the mismatch is reported");
        var state = host.GameState.Current;
        Assert.Equal("memory 95% vs screen 30%", state.Verification.Hp.Detail);
        Assert.Contains(state.Issues, i => i is { Subject: "Verification.Player.Hp", Severity: ValidationSeverity.Warning });
        Assert.Equal(950, state.Player.Hp); // The memory pair still wins the merge: verification reports, it does not override.
        await HunterHost.WaitUntil(() => runtime.Current.Modules.Single(m => m.Module == "Game State").Health == HealthLevel.Warning, "module health shows it");
        await HunterHost.WaitUntil(() => activity.GetRecent().Any(r => r.Kind == ActivityKind.VerificationMismatch), "the activity log records it");

        host.Memory.SimulateWrongHpOffset(null); // The offset is fixed.

        await HunterHost.WaitUntil(() => host.GameState.Current.Verification.Hp.Status == VerificationStatus.Verified, "they agree again");
        Assert.DoesNotContain(host.GameState.Current.Issues, i => i.Subject.StartsWith("Verification.", StringComparison.Ordinal));
        await HunterHost.WaitUntil(() => activity.GetRecent().Any(r => r.Kind == ActivityKind.VerificationRestored), "the recovery is recorded");
    }
}
