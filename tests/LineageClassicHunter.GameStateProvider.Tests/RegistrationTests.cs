using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.GameStateProvider.Configuration;
using LineageClassicHunter.GameStateProvider.DependencyInjection;
using LineageClassicHunter.GameStateProvider.Providers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.GameStateProvider.Tests;

public sealed class RegistrationTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private static ServiceProvider Build(IConfiguration configuration, bool withUpstream = true)
    {
        var services = new ServiceCollection().AddLogging();
        if (withUpstream)
        {
            services.AddSingleton<IProcessMonitor>(new FakeProcessMonitor());
            services.AddSingleton<IWindowTracker>(new FakeWindowTracker());
            services.AddSingleton<IMemoryInspector>(new FakeMemoryInspector());
        }

        services.AddGameState(configuration);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    [Fact]
    public void Live_RegistersProcessAndMemoryProviders_UnderTheirSpecInterfaces()
    {
        using var provider = Build(Config());

        var providers = provider.GetServices<IGameStateDataProvider>().ToArray();
        Assert.Equal([GameDataSourceKind.Process, GameDataSourceKind.Memory], providers.Select(p => p.Kind));
        Assert.IsType<ProcessDataProvider>(provider.GetRequiredService<IProcessDataProvider>());
        Assert.IsType<MemoryDataProvider>(provider.GetRequiredService<IMemoryDataProvider>());
        Assert.Same(provider.GetRequiredService<IProcessDataProvider>(), providers[0]);
        Assert.IsType<GameStateManager>(provider.GetRequiredService<IGameStateProvider>());

        var module = Assert.Single(provider.GetServices<IApplicationModule>());
        Assert.Equal("Game State", module.Name);
        Assert.Equal(400, module.Order);
    }

    [Fact]
    public void Simulation_RegistersOnlyTheMockProvider_AndNeedsNoUpstreamModules()
    {
        using var provider = Build(Config(("GameState:DataSource", "Simulation")), withUpstream: false);

        var only = Assert.Single(provider.GetServices<IGameStateDataProvider>());
        Assert.IsType<SimulatedGameDataProvider>(only);
        Assert.Equal(GameStateStatus.Ready, provider.GetRequiredService<IGameStateProvider>().Refresh().Status);
    }

    [Fact]
    public void Live_EndToEnd_FromUpstreamFakesToReadyState()
    {
        using var provider = Build(Config());
        ((FakeProcessMonitor)provider.GetRequiredService<IProcessMonitor>()).SetRunning();
        ((FakeWindowTracker)provider.GetRequiredService<IWindowTracker>()).SetAvailable();
        ((FakeMemoryInspector)provider.GetRequiredService<IMemoryInspector>()).SetAttached(
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerHp, 400),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerMaxHp, 500),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerX, 1.5f, MemoryValueType.Float),
            FakeMemoryInspector.Valid(GameStateFieldNames.PlayerY, 2.5f, MemoryValueType.Float));

        var state = provider.GetRequiredService<IGameStateProvider>().Refresh();

        Assert.Equal(GameStateStatus.Ready, state.Status);
        Assert.Equal(0.8, state.Player.HpRatio);
        Assert.Equal(new WorldPosition(1.5, 2.5), state.Player.Position);
    }

    [Theory]
    [InlineData("GameState:PollingIntervalMilliseconds", "10")]
    [InlineData("GameState:SimulatedMonsterCount", "500")]
    public void InvalidSettings_FailOnResolve(string key, string value)
    {
        using var provider = Build(Config((key, value)));

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<GameStateSettings>>().Value);
    }

    [Fact]
    public async Task Module_PollsWhileRunning_AndStops()
    {
        var settings = Options.Create(new GameStateSettings { PollingIntervalMilliseconds = 50 });
        var stub = new StubProvider("Stub", GameDataSourceKind.Simulation, 0);
        var manager = new GameStateManager([stub], TimeProvider.System, NullLogger<GameStateManager>.Instance);
        var module = new GameStateModule(manager, settings, TimeProvider.System, NullLogger<GameStateModule>.Instance);

        await module.InitializeAsync(TestContext.Current.CancellationToken);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (stub.CollectCount < 3)
        {
            Assert.True(DateTime.UtcNow < deadline, "Module did not poll.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        await module.ShutdownAsync(TestContext.Current.CancellationToken);
        var count = stub.CollectCount;
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.False(module.IsMonitoring);
        Assert.Equal(count, stub.CollectCount);
        module.Dispose(); // Idempotent after shutdown.
    }
}
