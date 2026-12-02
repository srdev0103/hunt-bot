using LineageClassicHunter.MemoryInspection.Native;

namespace LineageClassicHunter.MemoryInspection.Tests;

/// <summary>
/// SeDebugPrivilege handling: the real enabling, how its outcome is cached, and how it shapes the access-denied message.
/// </summary>
public sealed class ProcessPrivilegesTests
{
    [Fact]
    public void EnableDebugPrivilege_ReturnsAValidOutcome_WithoutThrowing()
    {
        // Elevated: Enabled. Not elevated: NotHeld. Either is correct; it must never throw or force anything.
        var result = ProcessPrivileges.EnableDebugPrivilege();

        Assert.Contains(result.State, new[] { DebugPrivilegeState.Enabled, DebugPrivilegeState.NotHeld, DebugPrivilegeState.Failed });
        if (result.State == DebugPrivilegeState.Enabled)
        {
            Assert.Equal(0, result.Error);
        }
    }

    [Fact]
    public void TheProvider_EnablesThePrivilegeOnce_AndCachesTheOutcome()
    {
        var calls = 0;
        var provider = new WindowsProcessMemoryProvider(() =>
        {
            calls++;
            return DebugPrivilegeState.Enabled;
        });

        provider.Open(Environment.ProcessId).Memory?.Dispose();
        provider.Open(0x7FFF_FFFC); // A second open (nonexistent process).
        _ = provider.DebugPrivilege;

        Assert.Equal(1, calls);
        Assert.Equal(DebugPrivilegeState.Enabled, provider.DebugPrivilege);
    }

    [Fact]
    public void AccessDeniedDetail_ExplainsTheSituation_PerPrivilegeState()
    {
        Assert.Contains("run this application as", WindowsProcessMemoryProvider.AccessDeniedDetail(DebugPrivilegeState.NotHeld), StringComparison.Ordinal);
        Assert.Contains("will not be forced", WindowsProcessMemoryProvider.AccessDeniedDetail(DebugPrivilegeState.Enabled), StringComparison.Ordinal);
        Assert.Contains("will not be forced", WindowsProcessMemoryProvider.AccessDeniedDetail(DebugPrivilegeState.Failed), StringComparison.Ordinal);
    }

    [Fact]
    public void AccessDeniedDetail_WhenNotElevated_AdvisesElevation_NotWhenAlreadyEnabled()
    {
        Assert.Contains("administrator", WindowsProcessMemoryProvider.AccessDeniedDetail(DebugPrivilegeState.NotHeld), StringComparison.Ordinal);
        // Once the privilege is held and the read is still denied, elevation is not the remedy (the process is protected).
        Assert.DoesNotContain("run this application as administrator", WindowsProcessMemoryProvider.AccessDeniedDetail(DebugPrivilegeState.Enabled), StringComparison.Ordinal);
    }

    [Fact]
    public void OpeningOwnProcess_StillSucceeds_WithThePrivilegeEnabled()
    {
        var result = new WindowsProcessMemoryProvider(() => DebugPrivilegeState.Enabled).Open(Environment.ProcessId);

        Assert.Equal(Abstractions.MemoryInspection.MemoryOpenStatus.Opened, result.Status);
        result.Memory!.Dispose();
    }
}
