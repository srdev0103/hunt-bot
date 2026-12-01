using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.WindowsIntegration.Configuration;
using LineageClassicHunter.WindowsIntegration.DependencyInjection;
using LineageClassicHunter.WindowsIntegration.Tests.Fakes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.WindowsIntegration.Tests;

public sealed class WindowsIntegrationModuleTests
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly FakeNativeProcessApi _processApi = new();

    private WindowsIntegrationModule CreateModule(out ProcessMonitor processMonitor)
    {
        var settings = Options.Create(new WindowsIntegrationSettings { GameProcessNames = ["Game"], PollingIntervalMilliseconds = 100 });
        processMonitor = new ProcessMonitor(_processApi, settings, NullLogger<ProcessMonitor>.Instance);
        var tracker = new WindowTracker(new FakeNativeWindowApi(), processMonitor, settings, NullLogger<WindowTracker>.Instance);
        return new WindowsIntegrationModule(processMonitor, tracker, settings, TimeProvider.System, NullLogger<WindowsIntegrationModule>.Instance);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitLimit;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Condition was not met in time.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Initialize_StartsPolling_AndDetectsProcessStartAndExit()
    {
        await using var module = CreateModule(out var monitor);

        await module.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.True(module.IsMonitoring);
        await WaitUntilAsync(() => monitor.Current.Status == GameProcessStatus.NotRunning);

        _processApi.Add("Game", 100);
        await WaitUntilAsync(() => monitor.Current.Status == GameProcessStatus.Running);

        _processApi.Remove(100);
        await WaitUntilAsync(() => monitor.Current.Status == GameProcessStatus.NotRunning);
    }

    [Fact]
    public async Task Shutdown_StopsPolling_AndIsIdempotent()
    {
        await using var module = CreateModule(out _);
        await module.InitializeAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => _processApi.EnumerationCount >= 2);

        await module.ShutdownAsync(TestContext.Current.CancellationToken);
        await module.ShutdownAsync(TestContext.Current.CancellationToken);
        var countAfterShutdown = _processApi.EnumerationCount;
        await Task.Delay(350, TestContext.Current.CancellationToken);

        Assert.False(module.IsMonitoring);
        Assert.Equal(countAfterShutdown, _processApi.EnumerationCount);
    }

    [Fact]
    public async Task SynchronousDispose_StopsPolling()
    {
        var module = CreateModule(out _);
        await module.InitializeAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => _processApi.EnumerationCount >= 1);

        module.Dispose();
        module.Dispose(); // idempotent

        Assert.False(module.IsMonitoring);
    }

    [Fact]
    public async Task Container_CanBeDisposedSynchronously_WhileModuleIsRunning()
    {
        var configuration = new ConfigurationBuilder().Build();
        var provider = new ServiceCollection().AddLogging().AddWindowsIntegration(configuration).BuildServiceProvider();
        var module = provider.GetRequiredService<WindowsIntegrationModule>();
        await module.InitializeAsync(TestContext.Current.CancellationToken);

        provider.Dispose(); // Previously threw: the module only implemented IAsyncDisposable.

        Assert.False(module.IsMonitoring);
    }

    [Fact]
    public async Task Initialize_Twice_Throws()
    {
        await using var module = CreateModule(out _);
        await module.InitializeAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => module.InitializeAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Module_RunsAfterCoreModules()
    {
        Assert.Equal(200, WindowsIntegrationModule.ModuleOrder);
    }

    [Fact]
    public void AddWindowsIntegration_RegistersServicesAndLifecycleModule()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new KeyValuePair<string, string?>("WindowsIntegration:GameProcessNames:0", "Game")])
            .Build();
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddWindowsIntegration(configuration)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.IsType<ProcessMonitor>(provider.GetRequiredService<IProcessMonitor>());
        Assert.IsType<WindowTracker>(provider.GetRequiredService<IWindowTracker>());
        Assert.Same(provider.GetRequiredService<WindowsIntegrationModule>(), Assert.Single(provider.GetServices<IApplicationModule>()));
        Assert.Equal(["Game"], provider.GetRequiredService<IOptions<WindowsIntegrationSettings>>().Value.GameProcessNames);
    }

    [Fact]
    public void AddWindowsIntegration_InvalidSettings_FailOnResolve()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new KeyValuePair<string, string?>("WindowsIntegration:PollingIntervalMilliseconds", "5")])
            .Build();
        using var provider = new ServiceCollection().AddLogging().AddWindowsIntegration(configuration).BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<WindowsIntegrationSettings>>().Value);
    }
}
