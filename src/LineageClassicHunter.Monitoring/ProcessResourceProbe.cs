using System.Diagnostics;

namespace LineageClassicHunter.Monitoring;

/// <summary>Raw resource counters of the application process.</summary>
internal sealed record ProcessCounters(TimeSpan TotalProcessorTime, long WorkingSetBytes, long PrivateBytes, int Threads, int Handles);

/// <summary>Reads the process's resource counters (replaceable in tests).</summary>
internal interface IProcessResourceProbe
{
    ProcessCounters Read();
}

/// <summary>Reads the current process's counters through <see cref="Process"/> (the documented .NET process API).</summary>
internal sealed class ProcessResourceProbe : IProcessResourceProbe
{
    public ProcessCounters Read()
    {
        using var process = Process.GetCurrentProcess();
        return new ProcessCounters(process.TotalProcessorTime, process.WorkingSet64, process.PrivateMemorySize64, process.Threads.Count, process.HandleCount);
    }
}
