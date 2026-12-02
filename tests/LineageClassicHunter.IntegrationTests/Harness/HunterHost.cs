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
using LineageClassicHunter.Detection.Capture;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.IntegrationTests.Harness;

/// <summary>How the scripted world reaches the application (combinable).</summary>
[Flags]
internal enum WorldExposure
{
    /// <summary>A priority-1000 game-state provider: fastest, for tests of the logic above the Game State Provider.</summary>
    Direct = 1,

    /// <summary>The player as process memory, read by the real Windows Integration + Memory Inspection (<see cref="GameMemoryImage"/>).</summary>
    MemoryPlayer = 2,

    /// <summary>Also the monster table in memory (implies <see cref="MemoryPlayer"/>).</summary>
    MemoryMonsters = 4,

    /// <summary>Monsters as screen pixels, found by the real Detection Engine (<see cref="SyntheticScreen"/>).</summary>
    Screen = 8,

    /// <summary>Player and monsters through the real memory path.</summary>
    Memory = MemoryPlayer | MemoryMonsters,

    /// <summary>With <see cref="Screen"/>: also draw the player's HP bar, read by the real screen analysis.</summary>
    ScreenHpBar = 16,

    /// <summary>With a memory exposure: leave HP out of memory, so the screen is the only HP source.</summary>
    MemoryWithoutHp = 32,

    /// <summary>
    /// With <see cref="Screen"/>: like a client whose memory cannot be read. The real Windows Integration finds this
    /// process, memory inspection is off, nothing supplies the player's position, and the application runs in
    /// player-relative mode (<c>GameState:PlayerRelativeWhenPositionUnknown</c>).
    /// </summary>
    ScreenOnly = 64,
}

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
    private readonly List<IDisposable> _edges;

    private HunterHost(
        ServiceProvider services,
        ScriptedWorld world,
        RecordingInputSender input,
        SerializingUiDispatcher dispatcher,
        string folder,
        GameMemoryImage? memory,
        SyntheticScreen? screen)
    {
        Services = services;
        World = world;
        Input = input;
        Dispatcher = dispatcher;
        _folder = folder;
        Memory = memory;
        Screen = screen;
        _edges = [.. new IDisposable?[] { memory, screen }.OfType<IDisposable>()];
    }

    /// <summary>The world's memory image, when exposed through memory.</summary>
    public GameMemoryImage? Memory { get; }

    /// <summary>The world's synthetic screen, when exposed through the screen.</summary>
    public SyntheticScreen? Screen { get; }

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
    /// <param name="exposure">How the world reaches the application (ignored when <paramref name="useGame"/> is false).</param>
    /// <param name="screenLabels">Monster names that get a sprite and a detection template (with <see cref="WorldExposure.Screen"/>).</param>
    public static HunterHost Create(
        IReadOnlyDictionary<string, string?>? settings = null,
        bool useGame = true,
        Action<IServiceCollection>? configure = null,
        WorldExposure exposure = WorldExposure.Direct,
        IEnumerable<string>? screenLabels = null)
    {
        if (useGame && exposure.HasFlag(WorldExposure.Screen) && !exposure.HasFlag(WorldExposure.Direct) && !exposure.HasFlag(WorldExposure.MemoryPlayer)
            && !exposure.HasFlag(WorldExposure.ScreenOnly))
        {
            throw new ArgumentException("The screen shows monsters only; the player must come from memory or the direct provider, or use ScreenOnly.", nameof(exposure));
        }

        var folder = Path.Combine(Path.GetTempPath(), "LineageClassicHunter.IntegrationTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        var world = new ScriptedWorld();
        var memory = useGame && (exposure & WorldExposure.Memory) != 0
            ? new GameMemoryImage(world, includeMonsters: exposure.HasFlag(WorldExposure.MemoryMonsters), includeHp: !exposure.HasFlag(WorldExposure.MemoryWithoutHp))
            : null;
        var screen = useGame && exposure.HasFlag(WorldExposure.Screen)
            ? new SyntheticScreen(world, Path.Combine(folder, "templates"), screenLabels ?? ["Orc"]) { DrawHpBar = exposure.HasFlag(WorldExposure.ScreenHpBar) }
            : null;

        var values = new Dictionary<string, string?>(useGame ? FastSettings : new Dictionary<string, string?>(), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in (memory?.Settings() ?? new Dictionary<string, string?>()).Concat(screen?.Settings() ?? new Dictionary<string, string?>()))
        {
            values[key] = value;
        }

        if (useGame && exposure.HasFlag(WorldExposure.ScreenOnly))
        {
            values["WindowsIntegration:GameProcessNames:0"] = GameMemoryImage.ProcessName;
            values["MemoryInspection:Enabled"] = "false";
            values["GameState:PlayerRelativeWhenPositionUnknown"] = "true";
        }

        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            values[key] = value;
        }

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, CompositionRoot.SettingsFileName), optional: false)
            .AddInMemoryCollection(values.Where(v => v.Value is not null))
            .Build();

        var input = new RecordingInputSender(world);
        var dispatcher = new SerializingUiDispatcher();
        var services = new ServiceCollection();
        if (useGame)
        {
            // Registered first: the modules use TryAdd, so these replace the real window tracker and SendInput sender.
            services.AddSingleton<IWindowTracker, FakeGameWindow>();
            services.AddSingleton<IInputSender>(input);
            if (exposure.HasFlag(WorldExposure.Direct))
            {
                services.AddSingleton<IGameStateDataProvider>(world);
            }

            if (screen is not null)
            {
                services.AddSingleton<IScreenCapture>(screen);
            }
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
        return new HunterHost(provider, world, input, dispatcher, folder, memory, screen);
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
            await Services.DisposeAsync(); // Stops every reader before the edges' memory is freed.
            _edges.ForEach(e => e.Dispose());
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
