using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.WindowsIntegration.Native;

namespace LineageClassicHunter.IntegrationTests.Harness;

/// <summary>
/// Replaces the Windows Process API at the very edge of Windows Integration, so the real <c>ProcessMonitor</c> sees a
/// controlled set of game processes (e.g. several game instances). Everything above it is the real application.
/// </summary>
/// <remarks>The process IDs are far above any real ones, so window queries for them find nothing.</remarks>
internal sealed class FakeNativeProcessApi : INativeProcessApi
{
    public const string GameProcessName = "lineage";

    private readonly Lock _sync = new();
    private readonly List<(int ProcessId, DateTimeOffset StartTime)> _processes = [];

    public void Add(int processId, DateTimeOffset startTime)
    {
        lock (_sync)
        {
            _processes.Add((processId, startTime));
        }
    }

    public void Remove(int processId)
    {
        lock (_sync)
        {
            _processes.RemoveAll(p => p.ProcessId == processId);
        }
    }

    public IReadOnlyList<NativeProcessEntry> GetProcessesByName(string processName)
    {
        lock (_sync)
        {
            return string.Equals(processName, GameProcessName, StringComparison.OrdinalIgnoreCase)
                ? [.. _processes.Select(p => new NativeProcessEntry(p.ProcessId, GameProcessName, 1))]
                : [];
        }
    }

    public NativeProcessDetails? QueryDetails(int processId)
    {
        lock (_sync)
        {
            return _processes.Any(p => p.ProcessId == processId)
                ? new NativeProcessDetails(_processes.First(p => p.ProcessId == processId).StartTime, @"C:\Games\Lineage\lineage.exe", ProcessBitness.Bit64, false, null)
                : null;
        }
    }

    public string? GetProcessName(int processId)
    {
        lock (_sync)
        {
            return _processes.Any(p => p.ProcessId == processId) ? GameProcessName : null;
        }
    }
}
