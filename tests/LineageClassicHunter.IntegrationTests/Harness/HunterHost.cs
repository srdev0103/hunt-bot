using System.IO;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Composition;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Threading;
using LineageClassicHunter.Automation.Input;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.IntegrationTests.Harness;

/// <summary>
/// The whole application, built by the real composition root from the shipped appsettings.json, with only the game
/// window, the game and the OS input queue replaced (see <see cref="ScriptedWorld"/> and <see cref="RecordingInputSender"/>).
/// </summary>
internal sealed class HunterHost : IAsyncDisposable
{
    /// <summary>Fast timings so a hunt plays out in about a second; everything else is the shipped configuration.</summary>
    public static readonly IReadOnlyDictionary<string, string?> FastSettings = new Dictionary<string, string?>
    {
        ["GameState:PollingIntervalMilliseconds"] = "50",
        ["WindowsIntegration:PollingIntervalMilliseconds"] = "100",
        ["Detection:Enabled"] = "false", // No templates and no real screen capture in tests.
        ["Hunting:TickIntervalMilliseconds"] = "50",
        ["Hunting:PostKillRecoverySeconds"] = "0.2",
        ["Hunting:GameUnavailableGraceSeconds"] = "0.5",
        ["Hunting:ErrorRetryIntervalSeconds"] = "0.3",
        ["Automation:TickIntervalMilliseconds"] = "20",
        ["Automation:ClickHoldMilliseconds"] = "0",
        ["Automation:KeyHoldMilliseconds"] = "0",
        ["Automation:MinInputIntervalMilliseconds"] = "0",
        ["Automation:AttackRepeatMilliseconds"] = "100",
        ["Automation:MoveRepeatMilliseconds"] = "100",
        ["Automation:HealRepeatMilliseconds"] = "100",
        ["Automation:FaultBackoffSeconds"] = "0.2",
        ["Automation:TargetClickOffsetY"] = "0", // Click exactly on the feet, so the world can tell attacks from moves.
        ["Automation:Keys:Heal"] = "F5",
        ["Automation:Keys:Rest"] = "F6",
    };

    private readonly string _folder;

    private HunterHost(ServiceProvider services, ScriptedWorld world, RecordingInputSender input, SerializingUiDispatcher dispatcher, string folder)
    {
        Services = services;
        World = world;
        Input = input;
        Dispatcher = dispatcher;
        _folder = folder;
    }

    public ServiceProvider Services { get; }

    public ScriptedWorld World { get; }

    public RecordingInputSender Input { get; }

    public SerializingUiDispatcher Dispatcher { get; }

    public string LogDirectory => Path.Combine(_folder, "logs");

    /// <summary>False keeps the temporary folder (logs) after disposal; the test then deletes it.</summary>
    public bool DeleteFolderOnDispose { get; set; } = true;

    public IApplicationManager Application => Services.GetRequiredService<IApplicationManager>();

    public IHuntingEngine Hunting => Services.GetRequiredService<IHuntingEngine>();

    public IHuntingSessionController Session => Services.GetRequiredService<IHuntingSessionController>();

    public IAutomationEngine Automation => Services.GetRequiredService<IAutomationEngine>();

    public IGameStateProvider GameState => Services.GetRequiredService<IGameStateProvider>();

    /// <summary>Builds the host.</summary>
    /// <param name="settings">Settings applied over <see cref="FastSettings"/> (null values remove a fast setting).</param>
    /// <param name="useGame">False builds the application exactly as shipped: no fake window, world or input.</param>
    /// <param name="configure">Extra registrations made before the composition root (e.g. a failing module).</param>
    public static HunterHost Create(
        IReadOnlyDictionary<string, string?>? settings = null,
        bool useGame = true,
        Action<IServiceCollection>? configure = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "LineageClassicHunter.IntegrationTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        var values = new Dictionary<string, string?>(useGame ? FastSettings : new Dictionary<string, string?>(), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            values[key] = value;
        }

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, CompositionRoot.SettingsFileName), optional: false)
            .AddInMemoryCollection(values.Where(v => v.Value is not null))
            .Build();

        var world = new ScriptedWorld();
        var input = new RecordingInputSender(world);
        var dispatcher = new SerializingUiDispatcher();
        var services = new ServiceCollection();
        if (useGame)
        {
            // Registered first: the modules use TryAdd, so these replace the real window tracker and SendInput sender.
            services.AddSingleton<IWindowTracker, FakeGameWindow>();
            services.AddSingleton<IInputSender>(input);
            services.AddSingleton<IGameStateDataProvider>(world);
        }

        configure?.Invoke(services);
        CompositionRoot.ConfigureServices(
            services,
            configuration,
            Path.Combine(folder, "logs"),
            new SettingsFileLocations(AppContext.BaseDirectory, Path.Combine(folder, SettingsFileLocations.UserSettingsFileName)));
        services.Replace(ServiceDescriptor.Singleton<IUiDispatcher>(dispatcher));

        var provider = CompositionRoot.BuildServiceProvider(services);
        world.Projection = provider.GetRequiredService<IOptions<ScreenProjection>>().Value;
        world.HealScanCode = VirtualKeys.TryParse("F5", out var healKey) ? input.ScanCodeOf(healKey) : throw new InvalidOperationException("F5 is not a known key.");
        return new HunterHost(provider, world, input, dispatcher, folder);
    }

    public Task StartAsync() => Application.StartAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (Application.State is ApplicationState.Running or ApplicationState.Faulted)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await Application.StopAsync(timeout.Token);
            }
        }
        finally
        {
            await Services.DisposeAsync();
            if (DeleteFolderOnDispose)
            {
                DeleteFolder(_folder);
            }
        }
    }

    public static void DeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    /// <summary>Polls until <paramref name="condition"/> holds; fails with <paramref name="because"/> after the timeout.</summary>
    public static async Task WaitUntil(Func<bool> condition, string because, double timeoutSeconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out after {timeoutSeconds}s waiting until {because}.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Lets the system run for a while (to show that something does NOT happen).</summary>
    public static Task Idle(int milliseconds) => Task.Delay(milliseconds, TestContext.Current.CancellationToken);
}
