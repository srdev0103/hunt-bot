using LineageClassicHunter.Abstractions.Application;

namespace LineageClassicHunter.Core.Tests.Fakes;

/// <summary>Configurable <see cref="IApplicationModule"/> that records lifecycle calls into a shared journal.</summary>
internal sealed class FakeModule(string name, int order, List<string> journal) : IApplicationModule
{
    private readonly Lock _journalLock = new();

    public string Name { get; } = name;

    public int Order { get; } = order;

    public Exception? ThrowOnInitialize { get; init; }

    public Exception? ThrowOnShutdown { get; init; }

    /// <summary>When set, initialization waits for this task (honouring cancellation).</summary>
    public Task? InitializeGate { get; init; }

    public int InitializeCount { get; private set; }

    public int ShutdownCount { get; private set; }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        InitializeCount++;
        if (InitializeGate is not null)
        {
            await InitializeGate.WaitAsync(cancellationToken);
        }

        if (ThrowOnInitialize is not null)
        {
            throw ThrowOnInitialize;
        }

        Record($"init:{Name}");
    }

    public Task ShutdownAsync(CancellationToken cancellationToken)
    {
        ShutdownCount++;
        Record($"shutdown:{Name}");
        if (ThrowOnShutdown is not null)
        {
            throw ThrowOnShutdown;
        }

        return Task.CompletedTask;
    }

    private void Record(string entry)
    {
        lock (_journalLock)
        {
            journal.Add(entry);
        }
    }
}
