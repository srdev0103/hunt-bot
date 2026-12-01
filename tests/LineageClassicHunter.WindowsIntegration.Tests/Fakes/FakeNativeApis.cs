using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.WindowsIntegration.Native;

namespace LineageClassicHunter.WindowsIntegration.Tests.Fakes;

internal sealed class FakeNativeProcessApi : INativeProcessApi
{
    public static readonly DateTimeOffset BaseTime = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly Lock _sync = new();
    private readonly List<(string Name, NativeProcessEntry Entry, NativeProcessDetails? Details)> _processes = [];
    private int _enumerationCount;

    public Exception? ThrowOnEnumerate { get; set; }

    public List<string> RequestedNames { get; } = [];

    public int EnumerationCount => Volatile.Read(ref _enumerationCount);

    public void Add(string name, int processId, int startOffsetSeconds = 0, ProcessBitness bitness = ProcessBitness.Bit64)
    {
        var details = new NativeProcessDetails(BaseTime.AddSeconds(startOffsetSeconds), $@"C:\Games\{name}.exe", bitness, false, null);
        AddRaw(name, processId, details);
    }

    public void AddRestricted(string name, int processId, string reason = "Access denied") =>
        AddRaw(name, processId, NativeProcessDetails.Restricted(reason));

    /// <summary>Process is enumerated but exits before details can be queried.</summary>
    public void AddVanishing(string name, int processId) => AddRaw(name, processId, null);

    public void Remove(int processId)
    {
        lock (_sync)
        {
            _processes.RemoveAll(p => p.Entry.ProcessId == processId);
        }
    }

    public IReadOnlyList<NativeProcessEntry> GetProcessesByName(string processName)
    {
        Interlocked.Increment(ref _enumerationCount);
        lock (_sync)
        {
            RequestedNames.Add(processName);
            if (ThrowOnEnumerate is not null)
            {
                throw ThrowOnEnumerate;
            }

            return [.. _processes.Where(p => string.Equals(p.Name, processName, StringComparison.OrdinalIgnoreCase)).Select(p => p.Entry)];
        }
    }

    public NativeProcessDetails? QueryDetails(int processId)
    {
        lock (_sync)
        {
            return _processes.FirstOrDefault(p => p.Entry.ProcessId == processId).Details;
        }
    }

    public string? GetProcessName(int processId)
    {
        lock (_sync)
        {
            return _processes.FirstOrDefault(p => p.Entry.ProcessId == processId).Name;
        }
    }

    private void AddRaw(string name, int processId, NativeProcessDetails? details)
    {
        lock (_sync)
        {
            _processes.Add((name, new NativeProcessEntry(processId, name, 1), details));
        }
    }
}

internal sealed class FakeNativeWindowApi : INativeWindowApi
{
    private readonly Dictionary<nint, NativeWindowInfo> _windows = [];

    public nint Foreground { get; set; }

    public Exception? ThrowOnEnumerate { get; set; }

    public NativeWindowInfo Add(
        int processId,
        nint handle,
        string title = "Game",
        string className = "GameWindowClass",
        int width = 800,
        int height = 600,
        bool visible = true,
        bool hasOwner = false,
        bool toolWindow = false,
        bool minimized = false,
        bool maximized = false,
        bool hung = false)
    {
        var info = new NativeWindowInfo(
            handle,
            processId,
            title,
            className,
            new ScreenRectangle(100, 100, width, height),
            new ScreenRectangle(108, 131, width - 16, height - 39),
            96,
            visible,
            minimized,
            maximized,
            hasOwner,
            toolWindow,
            hung);
        _windows[handle] = info;
        return info;
    }

    public void Update(nint handle, Func<NativeWindowInfo, NativeWindowInfo> change) => _windows[handle] = change(_windows[handle]);

    public void Remove(nint handle) => _windows.Remove(handle);

    public IReadOnlyList<nint> GetTopLevelWindows(int processId)
    {
        if (ThrowOnEnumerate is not null)
        {
            throw ThrowOnEnumerate;
        }

        return [.. _windows.Values.Where(w => w.ProcessId == processId).Select(w => w.Handle)];
    }

    public IReadOnlyList<nint> GetAllTopLevelWindows()
    {
        if (ThrowOnEnumerate is not null)
        {
            throw ThrowOnEnumerate;
        }

        return [.. _windows.Keys];
    }

    public NativeWindowInfo? GetWindowInfo(nint handle) => _windows.GetValueOrDefault(handle);

    public nint GetForegroundWindow() => Foreground;
}

internal sealed class FakeProcessMonitor : IProcessMonitor
{
    public GameProcessSnapshot Current { get; set; } = GameProcessSnapshot.Initial;

    public int RefreshCount { get; private set; }

    public event EventHandler<GameProcessChangedEventArgs>? Changed;

    public void SetRunning(int processId) =>
        Current = new GameProcessSnapshot(
            GameProcessStatus.Running,
            new GameProcessInfo(processId, "Game", 1, FakeNativeProcessApi.BaseTime, null, ProcessBitness.Bit64, false, null),
            [],
            null);

    public GameProcessSnapshot Refresh()
    {
        RefreshCount++;
        Changed?.Invoke(this, new GameProcessChangedEventArgs(Current, Current));
        return Current;
    }

    public bool SelectProcess(int processId) => false;

    public void ClearSelection()
    {
    }
}
