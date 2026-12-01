using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Core.Application;
using LineageClassicHunter.Core.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace LineageClassicHunter.Core.Tests.Application;

public sealed class ApplicationManagerTests
{
    private readonly List<string> _journal = [];

    private static ApplicationManager CreateManager(params IApplicationModule[] modules) =>
        new(modules, NullLogger<ApplicationManager>.Instance);

    [Fact]
    public void NewManager_IsCreated_WithNoError()
    {
        using var manager = CreateManager();

        Assert.Equal(ApplicationState.Created, manager.State);
        Assert.Null(manager.LastError);
    }

    [Fact]
    public void Constructor_OrdersModulesByOrderThenName()
    {
        using var manager = CreateManager(
            new FakeModule("B", 10, _journal),
            new FakeModule("C", 5, _journal),
            new FakeModule("A", 10, _journal));

        Assert.Equal(["C", "A", "B"], manager.Modules.Select(m => m.Name));
    }

    [Fact]
    public void Constructor_RejectsDuplicateModuleNames()
    {
        var ex = Assert.Throws<ArgumentException>(() => CreateManager(
            new FakeModule("Same", 1, _journal),
            new FakeModule("same", 2, _journal)));

        Assert.Contains("same", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StartAsync_InitializesModulesInOrder_AndBecomesRunning()
    {
        using var manager = CreateManager(
            new FakeModule("Second", 2, _journal),
            new FakeModule("First", 1, _journal));

        await manager.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApplicationState.Running, manager.State);
        Assert.Equal(["init:First", "init:Second"], _journal);
    }

    [Fact]
    public async Task StartAsync_WithNoModules_BecomesRunning()
    {
        using var manager = CreateManager();

        await manager.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApplicationState.Running, manager.State);
    }

    [Fact]
    public async Task StartAndStop_RaiseStateChangedForEveryTransition()
    {
        using var manager = CreateManager(new FakeModule("M", 1, _journal));
        var transitions = new List<(ApplicationState From, ApplicationState To)>();
        manager.StateChanged += (_, e) => transitions.Add((e.Previous, e.Current));

        await manager.StartAsync(TestContext.Current.CancellationToken);
        await manager.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                (ApplicationState.Created, ApplicationState.Starting),
                (ApplicationState.Starting, ApplicationState.Running),
                (ApplicationState.Running, ApplicationState.Stopping),
                (ApplicationState.Stopping, ApplicationState.Stopped),
            ],
            transitions);
    }

    [Fact]
    public async Task StartAsync_WhenAlreadyRunning_ThrowsAndDoesNotReinitialize()
    {
        var module = new FakeModule("M", 1, _journal);
        using var manager = CreateManager(module);
        await manager.StartAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1, module.InitializeCount);
        Assert.Equal(ApplicationState.Running, manager.State);
    }

    [Fact]
    public async Task StartAsync_CalledConcurrently_InitializesOnlyOnce()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var module = new FakeModule("M", 1, _journal) { InitializeGate = gate.Task };
        using var manager = CreateManager(module);

        var first = manager.StartAsync(TestContext.Current.CancellationToken);
        var second = manager.StartAsync(TestContext.Current.CancellationToken);
        gate.SetResult();

        await first;
        await Assert.ThrowsAsync<InvalidOperationException>(() => second);
        Assert.Equal(1, module.InitializeCount);
        Assert.Equal(ApplicationState.Running, manager.State);
    }

    [Fact]
    public async Task StopAsync_ShutsDownModulesInReverseOrder()
    {
        using var manager = CreateManager(
            new FakeModule("First", 1, _journal),
            new FakeModule("Second", 2, _journal));
        await manager.StartAsync(TestContext.Current.CancellationToken);
        _journal.Clear();

        await manager.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApplicationState.Stopped, manager.State);
        Assert.Equal(["shutdown:Second", "shutdown:First"], _journal);
    }

    [Fact]
    public async Task StopAsync_IsIdempotent()
    {
        var module = new FakeModule("M", 1, _journal);
        using var manager = CreateManager(module);
        await manager.StartAsync(TestContext.Current.CancellationToken);

        await manager.StopAsync(TestContext.Current.CancellationToken);
        await manager.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApplicationState.Stopped, manager.State);
        Assert.Equal(1, module.ShutdownCount);
    }

    [Fact]
    public async Task StopAsync_BeforeStart_GoesToStopped()
    {
        using var manager = CreateManager(new FakeModule("M", 1, _journal));

        await manager.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApplicationState.Stopped, manager.State);
        Assert.Empty(_journal);
    }

    [Fact]
    public async Task StartAsync_AfterStop_Throws()
    {
        using var manager = CreateManager();
        await manager.StartAsync(TestContext.Current.CancellationToken);
        await manager.StopAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartAsync(TestContext.Current.CancellationToken));
        Assert.Equal(ApplicationState.Stopped, manager.State);
    }

    [Fact]
    public async Task StartAsync_WhenModuleFails_RollsBackInitializedModules_AndFaults()
    {
        var failure = new InvalidOperationException("boom");
        var first = new FakeModule("First", 1, _journal);
        var failing = new FakeModule("Failing", 2, _journal) { ThrowOnInitialize = failure };
        var never = new FakeModule("Never", 3, _journal);
        using var manager = CreateManager(first, failing, never);
        ApplicationStateChangedEventArgs? faultedArgs = null;
        manager.StateChanged += (_, e) => faultedArgs = e.Current == ApplicationState.Faulted ? e : faultedArgs;

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartAsync(TestContext.Current.CancellationToken));

        Assert.Same(failure, thrown);
        Assert.Equal(ApplicationState.Faulted, manager.State);
        Assert.Same(failure, manager.LastError);
        Assert.Same(failure, faultedArgs?.Error);
        Assert.Equal(["init:First", "shutdown:First"], _journal);
        Assert.Equal(0, failing.ShutdownCount);
        Assert.Equal(0, never.InitializeCount);
    }

    [Fact]
    public async Task StopAsync_AfterFault_GoesToStopped_WithoutShuttingDownAgain()
    {
        var first = new FakeModule("First", 1, _journal);
        using var manager = CreateManager(first, new FakeModule("Failing", 2, _journal) { ThrowOnInitialize = new InvalidOperationException() });
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartAsync(TestContext.Current.CancellationToken));

        await manager.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApplicationState.Stopped, manager.State);
        Assert.Equal(1, first.ShutdownCount);
    }

    [Fact]
    public async Task StartAsync_WhenCancelled_RollsBack_AndStops()
    {
        using var cts = new CancellationTokenSource();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new FakeModule("First", 1, _journal);
        var slow = new FakeModule("Slow", 2, _journal) { InitializeGate = gate.Task };
        using var manager = CreateManager(first, slow);

        var start = manager.StartAsync(cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Equal(ApplicationState.Stopped, manager.State);
        Assert.Null(manager.LastError);
        Assert.Equal(["init:First", "shutdown:First"], _journal);
    }

    [Fact]
    public async Task StopAsync_WhenModuleShutdownFails_ContinuesWithOtherModules()
    {
        var first = new FakeModule("First", 1, _journal);
        var failing = new FakeModule("Failing", 2, _journal) { ThrowOnShutdown = new InvalidOperationException("shutdown failed") };
        var third = new FakeModule("Third", 3, _journal);
        using var manager = CreateManager(first, failing, third);
        await manager.StartAsync(TestContext.Current.CancellationToken);
        _journal.Clear();

        await manager.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApplicationState.Stopped, manager.State);
        Assert.Equal(["shutdown:Third", "shutdown:Failing", "shutdown:First"], _journal);
    }

    [Fact]
    public async Task StateChangedSubscriberException_DoesNotBreakLifecycle_OrOtherSubscribers()
    {
        using var manager = CreateManager();
        var received = new List<ApplicationState>();
        manager.StateChanged += (_, _) => throw new InvalidOperationException("subscriber failure");
        manager.StateChanged += (_, e) => received.Add(e.Current);

        await manager.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApplicationState.Running, manager.State);
        Assert.Equal([ApplicationState.Starting, ApplicationState.Running], received);
    }
}
