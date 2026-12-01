using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.MemoryInspection.Configuration;
using LineageClassicHunter.MemoryInspection.Reading;
using LineageClassicHunter.MemoryInspection.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection.Tests;

public sealed class MemoryInspectorTests
{
    private const ulong ModuleBase = 0x1_4000_0000;

    private readonly FakeProcessMonitor _processMonitor = new();
    private readonly FakeProcessMemoryProvider _provider = new();
    private readonly ManualTimeProvider _time = new();

    public MemoryInspectorTests()
    {
        _provider.OnOpen = pid =>
        {
            var memory = new SimulatedProcessMemory(processId: pid).AddModule("Game.exe", ModuleBase, 0x1000);
            memory.WriteInt32(ModuleBase + 0x10, 500);
            return new MemoryOpenResult(MemoryOpenStatus.Opened, memory, null);
        };
    }

    private MemoryInspector Create(bool enabled = true, params MemoryFieldDefinition[] fields)
    {
        var settings = Options.Create(new MemoryInspectionSettings { Enabled = enabled, OpenRetryIntervalSeconds = 5, Fields = [.. fields] });
        return new MemoryInspector(_processMonitor, _provider, new MemoryDataReader(settings), settings, _time, NullLogger<MemoryInspector>.Instance);
    }

    private static MemoryFieldDefinition HpField(double? max = null) =>
        new() { Name = "Hp", Path = "Game.exe+10", Type = MemoryValueType.Int32, Max = max };

    [Fact]
    public void Refresh_NoProcess()
    {
        using var inspector = Create();

        Assert.Equal(MemoryInspectionStatus.NoProcess, inspector.Refresh().Status);
        Assert.Equal(0, _provider.OpenCount);
    }

    [Fact]
    public void Refresh_Disabled_NeverOpensProcesses()
    {
        _processMonitor.SetRunning(100);
        using var inspector = Create(enabled: false);

        Assert.Equal(MemoryInspectionStatus.Disabled, inspector.Refresh().Status);
        Assert.Equal(0, _provider.OpenCount);
    }

    [Fact]
    public void Refresh_AttachesOnce_AndReadsFieldsEveryTime()
    {
        _processMonitor.SetRunning(100);
        using var inspector = Create(fields: HpField());

        var first = inspector.Refresh();
        var memory = (SimulatedProcessMemory)_provider.Opened[0];
        memory.WriteInt32(ModuleBase + 0x10, 420);
        var second = inspector.Refresh();

        Assert.Equal(MemoryInspectionStatus.Attached, first.Status);
        Assert.Equal(100, first.ProcessId);
        Assert.Equal(500, first.Find("hp")!.Value);
        Assert.Equal(420, second.Find("Hp")!.Value);
        Assert.Equal(1, _provider.OpenCount);
    }

    [Fact]
    public void Refresh_AttachedWithoutFields_ExplainsWhy()
    {
        _processMonitor.SetRunning(100);
        using var inspector = Create();

        var snapshot = inspector.Refresh();

        Assert.Equal(MemoryInspectionStatus.Attached, snapshot.Status);
        Assert.Contains("MemoryInspection:Fields", snapshot.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ProcessExit_ClosesSession_AndRestart_OpensANewOne()
    {
        _processMonitor.SetRunning(100);
        using var inspector = Create(fields: HpField());
        inspector.Refresh();
        var firstSession = (SimulatedProcessMemory)_provider.Opened[0];

        _processMonitor.SetNotRunning();
        Assert.Equal(MemoryInspectionStatus.NoProcess, inspector.Refresh().Status);
        Assert.True(firstSession.Disposed);

        _processMonitor.SetRunning(101, startSeconds: 30);
        Assert.Equal(MemoryInspectionStatus.Attached, inspector.Refresh().Status);
        Assert.Equal(2, _provider.OpenCount);
    }

    [Fact]
    public void ProcessIdReuse_ReopensSession()
    {
        _processMonitor.SetRunning(100, startSeconds: 0);
        using var inspector = Create();
        inspector.Refresh();

        _processMonitor.SetRunning(100, startSeconds: 99); // Same PID, different process instance.
        inspector.Refresh();

        Assert.Equal(2, _provider.OpenCount);
        Assert.True(((SimulatedProcessMemory)_provider.Opened[0]).Disposed);
    }

    [Fact]
    public void DeadSession_IsReplaced()
    {
        _processMonitor.SetRunning(100);
        using var inspector = Create();
        inspector.Refresh();

        ((SimulatedProcessMemory)_provider.Opened[0]).Alive = false;
        inspector.Refresh();

        Assert.Equal(2, _provider.OpenCount);
    }

    [Fact]
    public void AccessDenied_IsReported_AndRetriedOnlyAfterTheInterval()
    {
        _processMonitor.SetRunning(100);
        _provider.OnOpen = _ => new MemoryOpenResult(MemoryOpenStatus.AccessDenied, null, "denied");
        using var inspector = Create();

        var snapshot = inspector.Refresh();
        inspector.Refresh();
        inspector.Refresh();

        Assert.Equal(MemoryInspectionStatus.AccessDenied, snapshot.Status);
        Assert.Equal("denied", snapshot.Detail);
        Assert.Equal(1, _provider.OpenCount);

        _time.Advance(TimeSpan.FromSeconds(6));
        inspector.Refresh();
        Assert.Equal(2, _provider.OpenCount);
    }

    [Theory]
    [InlineData(MemoryOpenStatus.Unsupported, MemoryInspectionStatus.Unsupported)]
    [InlineData(MemoryOpenStatus.Failed, MemoryInspectionStatus.Error)]
    [InlineData(MemoryOpenStatus.ProcessNotFound, MemoryInspectionStatus.NoProcess)]
    public void OpenFailures_MapToStatuses(MemoryOpenStatus openStatus, MemoryInspectionStatus expected)
    {
        _processMonitor.SetRunning(100);
        _provider.OnOpen = _ => new MemoryOpenResult(openStatus, null, "x");
        using var inspector = Create();

        Assert.Equal(expected, inspector.Refresh().Status);
    }

    [Fact]
    public void Changed_IsRaisedOnlyWhenValuesOrStatusChange()
    {
        _processMonitor.SetRunning(100);
        using var inspector = Create(fields: HpField());
        var events = 0;
        inspector.Changed += (_, _) => events++;

        inspector.Refresh();
        inspector.Refresh();
        Assert.Equal(1, events);

        ((SimulatedProcessMemory)_provider.Opened[0]).WriteInt32(ModuleBase + 0x10, 1);
        inspector.Refresh();
        Assert.Equal(2, events);
    }

    [Fact]
    public void ValidFieldCount_ReflectsValidation()
    {
        _processMonitor.SetRunning(100);
        using var inspector = Create(fields: HpField(max: 100));

        var snapshot = inspector.Refresh();

        Assert.Equal(0, snapshot.ValidFieldCount);
        Assert.Equal(MemoryFieldStatus.OutOfRange, snapshot.Fields[0].Status);
    }

    [Fact]
    public void Dispose_ClosesSession_AndRefreshThrows()
    {
        _processMonitor.SetRunning(100);
        var inspector = Create();
        inspector.Refresh();

        inspector.Dispose();

        Assert.True(((SimulatedProcessMemory)_provider.Opened[0]).Disposed);
        Assert.Throws<ObjectDisposedException>(() => inspector.Refresh());
    }
}
