using System.IO;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Composition;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Tests.Fakes;
using LineageClassicHunter.App.Theming;
using LineageClassicHunter.App.Threading;
using LineageClassicHunter.App.ViewModels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.App.Tests.Composition;

public sealed class CompositionRootTests : IDisposable
{
    private readonly string _logDirectory =
        Path.Combine(Path.GetTempPath(), "LineageClassicHunter.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_logDirectory))
            {
                Directory.Delete(_logDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup.
        }
    }

    private ServiceProvider BuildProvider(IConfiguration configuration)
    {
        // Settings files in a temporary folder so tests never touch the user's real settings.
        var settingsFiles = new SettingsFileLocations(AppContext.BaseDirectory, Path.Combine(_logDirectory, "usersettings.json"));
        var services = CompositionRoot.ConfigureServices(new ServiceCollection(), configuration, _logDirectory, settingsFiles);
        // WpfUiDispatcher requires a running WPF Application; replace it for headless tests.
        services.Replace(ServiceDescriptor.Singleton<IUiDispatcher, ImmediateUiDispatcher>());
        return CompositionRoot.BuildServiceProvider(services);
    }

    private static IConfiguration InMemory(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    [Fact]
    public void ShippedAppSettings_LoadAndProduceAValidContainer()
    {
        var configuration = CompositionRoot.BuildConfiguration(AppContext.BaseDirectory);

        using var provider = BuildProvider(configuration);

        Assert.Equal("Lineage Classic Hunter", configuration["Application:Title"]);
        Assert.NotNull(provider.GetRequiredService<IApplicationManager>());
    }

    /// <summary>
    /// The shipped defaults must not identify a game: otherwise the tests built from them would find and inspect whatever
    /// game happens to be running on the machine. Each user's game goes in their own <c>usersettings.json</c>.
    /// </summary>
    [Fact]
    public void ShippedAppSettings_IdentifyNoGame()
    {
        var configuration = CompositionRoot.BuildConfiguration(AppContext.BaseDirectory);

        var names = configuration.GetSection("WindowsIntegration:GameProcessNames").GetChildren()
            .Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();

        Assert.True(
            names.Count == 0,
            $"appsettings.json ships game process names ({string.Join(", ", names)}). Set them in the Settings panel " +
            "(saved to %LOCALAPPDATA%\\LineageClassicHunter\\usersettings.json) instead.");
        Assert.True(string.IsNullOrEmpty(configuration["WindowsIntegration:WindowClassName"]), "appsettings.json ships a window class.");
        Assert.True(string.IsNullOrEmpty(configuration["WindowsIntegration:WindowTitleContains"]), "appsettings.json ships a window title.");
    }

    /// <summary>
    /// The application manager depends on every module and Module 10 observes the application manager: that must not be a
    /// constructor cycle (the container cannot detect it through factory registrations and would deadlock, not throw).
    /// </summary>
    [Fact(Timeout = 20_000)]
    public async Task ApplicationManagerAndMonitoring_ResolveWithoutADependencyCycle()
    {
        await Task.Run(() =>
        {
            using var provider = BuildProvider(InMemory());

            var manager = provider.GetRequiredService<IApplicationManager>();
            var status = provider.GetRequiredService<Abstractions.Monitoring.IRuntimeStatusMonitor>().Current;

            Assert.Equal(manager.State, status.Application);
            Assert.NotEmpty(provider.GetRequiredService<Abstractions.Monitoring.IDiagnosticsProvider>().Create().Sections);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Container_ResolvesCoreServicesAsSingletons()
    {
        using var provider = BuildProvider(InMemory());

        Assert.Same(provider.GetRequiredService<IApplicationManager>(), provider.GetRequiredService<IApplicationManager>());
        Assert.Same(provider.GetRequiredService<IActivityFeed>(), provider.GetRequiredService<IActivityFeed>());
        Assert.Same(provider.GetRequiredService<DashboardViewModel>(), provider.GetRequiredService<DashboardViewModel>());
        Assert.NotNull(provider.GetRequiredService<ILogger<CompositionRootTests>>());
    }

    [Fact]
    public async Task Container_RunsApplicationLifecycle_AndReportsItThroughLoggingAndDashboard()
    {
        using var provider = BuildProvider(InMemory());
        var manager = provider.GetRequiredService<IApplicationManager>();
        var dashboard = provider.GetRequiredService<DashboardViewModel>();

        await manager.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ApplicationState.Running, dashboard.ApplicationState);

        await manager.StopAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ApplicationState.Stopped, dashboard.ApplicationState);

        Assert.Contains(dashboard.RecentActivity, e => e.Message == "Application started");
        Assert.Contains(dashboard.RecentActivity, e => e.Message == "Application stopped");
        Assert.Contains(dashboard.RecentActivity, e => e.Message == "Application state changed Starting -> Running");
    }

    [Fact]
    public void Modules_AreRegisteredInIntegrationOrder_AndDefaultToNotConfigured()
    {
        using var provider = BuildProvider(CompositionRoot.BuildConfiguration(AppContext.BaseDirectory));

        var modules = provider.GetServices<IApplicationModule>().OrderBy(m => m.Order).Select(m => m.Name);
        // Logging & Monitoring starts first (and stops last) so that it observes the whole run.
        Assert.Equal(["Logging & Monitoring", "Windows Integration", "Memory Inspection", "Screen Analysis", "Game State", "Detection", "Monster Tracking", "Decision Engine", "Hunting Engine", "Automation"], modules);
        Assert.NotNull(provider.GetRequiredService<Abstractions.Monitoring.IActivityLogger>());
        Assert.NotNull(provider.GetRequiredService<Abstractions.Monitoring.IHuntingStatisticsMonitor>());
        Assert.NotNull(provider.GetRequiredService<Abstractions.Monitoring.IErrorLog>());
        Assert.Equal(GameProcessStatus.NotConfigured, provider.GetRequiredService<IProcessMonitor>().Refresh().Status);
        Assert.Equal(MemoryInspectionStatus.NoProcess, provider.GetRequiredService<IMemoryInspector>().Refresh().Status);
        Assert.Equal(GameStateStatus.Unavailable, provider.GetRequiredService<IGameStateProvider>().Refresh().Status);
    }

    [Fact]
    public void SimulationDataSource_ProducesAReadyGameStateWithoutTheGame()
    {
        using var provider = BuildProvider(InMemory(("GameState:DataSource", "Simulation")));

        var state = provider.GetRequiredService<IGameStateProvider>().Refresh();
        var tracking = provider.GetRequiredService<Abstractions.Tracking.IMonsterTracker>().Update();

        Assert.Equal(GameStateStatus.Ready, state.Status);
        Assert.NotEmpty(state.Monsters);
        Assert.Equal(state.Monsters.Count, tracking.Monsters.Count); // Simulated monsters flow into tracking.

        // ...and into the decision engine, which picks one of them.
        var decision = provider.GetRequiredService<Abstractions.Decision.IDecisionAdvisor>().Evaluate().Result!;
        Assert.Contains(decision.Action, new[] { Abstractions.Decision.DecisionAction.Approach, Abstractions.Decision.DecisionAction.Attack });
        Assert.Contains(tracking.Monsters, m => m.TrackId == decision.Target!.TrackId);
    }

    [Fact]
    public async Task SimulatedWorld_HuntingEngineRunsTheFullPipeline()
    {
        using var provider = BuildProvider(InMemory(("GameState:DataSource", "Simulation"), ("Hunting:TickIntervalMilliseconds", "50")));
        var gameState = provider.GetRequiredService<IGameStateProvider>();
        var tracker = provider.GetRequiredService<Abstractions.Tracking.IMonsterTracker>();
        var hunting = provider.GetRequiredService<Abstractions.Hunting.IHuntingEngine>();
        gameState.Refresh();
        tracker.Update();

        Assert.True(hunting.Start().Accepted);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (hunting.Current.State is not (Abstractions.Hunting.HuntingState.Targeting or Abstractions.Hunting.HuntingState.Attacking))
        {
            Assert.True(DateTime.UtcNow < deadline, $"Hunting stayed {hunting.Current.State}: {hunting.Current.Reason}");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.NotNull(hunting.Current.Target);
        Assert.Equal(Abstractions.Hunting.HuntingCommandKind.Execute, hunting.Current.LastCommand!.Kind);
        Assert.True((await hunting.StopAsync(TestContext.Current.CancellationToken)).Accepted);
    }

    [Fact]
    public void InvalidMemoryInspectionSettings_FailAtBuildTime()
    {
        Assert.Throws<OptionsValidationException>(() => BuildProvider(InMemory(
            ("MemoryInspection:Fields:0:Name", "Hp"),
            ("MemoryInspection:Fields:0:Path", "Game.exe+"))));
    }

    [Fact]
    public void InvalidWindowsIntegrationSettings_FailAtBuildTime()
    {
        Assert.Throws<OptionsValidationException>(() => BuildProvider(InMemory(("WindowsIntegration:PollingIntervalMilliseconds", "1"))));
    }

    [Fact]
    public void InvalidApplicationSettings_FailAtBuildTime()
    {
        Assert.Throws<OptionsValidationException>(() => BuildProvider(InMemory(("Application:Title", ""))));
    }

    [Fact]
    public void InvalidLoggingSettings_FailAtRegistration()
    {
        Assert.Throws<InvalidOperationException>(() => BuildProvider(InMemory(("ApplicationLogging:ActivityFeedCapacity", "-1"))));
    }

    [Fact]
    public void Container_ResolvesThePhase9Services()
    {
        using var provider = BuildProvider(InMemory(("Ui:Theme", "Dark")));

        Assert.Equal(AppTheme.Dark, provider.GetRequiredService<IThemeService>().Theme);
        Assert.True(provider.GetRequiredService<IThemeService>().IsDark);
        Assert.Equal(Path.Combine(_logDirectory, "usersettings.json"), provider.GetRequiredService<ISettingsService>().UserSettingsPath);
        Assert.NotNull(provider.GetRequiredService<ISettingsDialog>());
        Assert.NotNull(provider.GetRequiredService<IWindowCandidateProvider>());
    }

    [Fact]
    public void InvalidTheme_FailsAtBuildTime()
    {
        Assert.Throws<InvalidOperationException>(() => BuildProvider(InMemory(("Ui:Theme", "Purple"))));
    }

    [Fact]
    public void ValidateSettings_ShippedAppSettingsAreValid()
    {
        Assert.Empty(CompositionRoot.ValidateSettings(CompositionRoot.BuildConfiguration(AppContext.BaseDirectory)));
    }

    [Fact]
    public void ValidateSettings_ReportsEveryProblem_WithoutThrowing()
    {
        var errors = CompositionRoot.ValidateSettings(InMemory(
            ("WindowsIntegration:PollingIntervalMilliseconds", "1"),
            ("Decision:AttackRange", "far"),
            ("Automation:Keys:Heal", "NotAKey"),
            ("ApplicationLogging:ActivityFeedCapacity", "-1")));

        Assert.Contains(errors, e => e.Contains("PollingIntervalMilliseconds", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("AttackRange", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Keys:Heal", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("ActivityFeedCapacity", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateSettings_InvalidDataSource_IsReportedNotThrown()
    {
        var errors = CompositionRoot.ValidateSettings(InMemory(("GameState:DataSource", "Imaginary")));

        Assert.Contains(errors, e => e.Contains("DataSource", StringComparison.Ordinal) || e.Contains("Imaginary", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildConfiguration_LayersUserSettingsOverTheDefaults()
    {
        var userFile = Path.Combine(_logDirectory, "layer", "usersettings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(userFile)!);
        File.WriteAllText(userFile, """{ "Application": { "Title": "Mine" }, "Ui": { "Theme": "Light" } }""");

        var configuration = CompositionRoot.BuildConfiguration(new SettingsFileLocations(AppContext.BaseDirectory, userFile));

        Assert.Equal("Mine", configuration["Application:Title"]);
        Assert.Equal("Light", configuration["Ui:Theme"]);
        Assert.Equal("Live", configuration["GameState:DataSource"]); // Untouched defaults remain.
    }

    [Fact]
    public void BuildConfiguration_MissingUserSettingsFile_IsFine()
    {
        var configuration = CompositionRoot.BuildConfiguration(
            new SettingsFileLocations(AppContext.BaseDirectory, Path.Combine(_logDirectory, "absent", "usersettings.json")));

        Assert.Equal("Lineage Classic Hunter", configuration["Application:Title"]);
    }

    [Fact]
    public void MissingSettingsFile_Throws()
    {
        var emptyDirectory = Directory.CreateDirectory(Path.Combine(_logDirectory, "empty")).FullName;

        Assert.Throws<FileNotFoundException>(() => CompositionRoot.BuildConfiguration(emptyDirectory));
    }
}
