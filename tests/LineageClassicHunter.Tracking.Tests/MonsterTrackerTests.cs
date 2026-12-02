using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Tracking.Configuration;
using LineageClassicHunter.Tracking.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Tracking.Tests;

internal sealed class FakeGameStateProvider : IGameStateProvider
{
    public GameState Current { get; private set; } = GameState.Initial;

    public event EventHandler<GameStateChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(DateTimeOffset at, params MonsterState[] monsters) => Publish(GameStateStatus.Ready, at, monsters);

    public void Publish(GameStateStatus status, DateTimeOffset at, params MonsterState[] monsters)
    {
        var previous = Current;
        Current = previous with { Sequence = previous.Sequence + 1, Timestamp = at, Status = status, Monsters = monsters };
        Changed?.Invoke(this, new GameStateChangedEventArgs(previous, Current));
    }

    public GameState Refresh() => Current;
}

internal sealed class FakeDetector : IMonsterDetector
{
    public DetectionSnapshot Current { get; private set; } = DetectionSnapshot.Initial;

    public event EventHandler<DetectionChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(DateTimeOffset at, params MonsterDetection[] detections)
    {
        var previous = Current;
        Current = new DetectionSnapshot(DetectionStatus.Ok, previous.FrameNumber + 1, at, detections, TimeSpan.Zero, null);
        Changed?.Invoke(this, new DetectionChangedEventArgs(previous, Current));
    }

    public DetectionSnapshot Detect() => Current;
}

internal sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

public sealed class MonsterTrackerTests
{
    private const int Map = 4;

    private readonly FakeGameStateProvider _state = new();
    private readonly FakeDetector _detector = new();
    private readonly ManualTimeProvider _time = new();

    private MonsterTracker Create(Action<TrackingSettings>? configure = null)
    {
        var settings = new TrackingSettings();
        configure?.Invoke(settings);
        return new MonsterTracker(_state, _detector, Options.Create(settings), _time, NullLogger<MonsterTracker>.Instance);
    }

    private static MonsterState Monster(long id, double x, double y, string name = "Orc", double? hp = 1.0, bool alive = true) =>
        new(id, name, new WorldPosition(x, y, Map), hp, alive);

    private static MonsterDetection Seen(double x, double y, string label = "Orc", double confidence = 0.95) =>
        new(label, new ScreenRectangle(0, 0, 10, 10), confidence, new WorldPosition(x, y, Map));

    private DateTimeOffset Now => _time.GetUtcNow();

    [Fact]
    public void GameStateMonsters_BecomeTracks_WithStableIds()
    {
        using var tracker = Create();
        _state.Publish(Now, Monster(501, 10, 10), Monster(502, 20, 20, "Goblin"));

        var first = tracker.Update();
        _time.Advance(TimeSpan.FromSeconds(1));
        _state.Publish(Now, Monster(502, 21, 20, "Goblin"), Monster(501, 10, 11));
        var second = tracker.Update();

        Assert.Equal([1L, 2L], first.Monsters.Select(m => m.TrackId));
        Assert.Equal([501L, 502L], second.Monsters.Select(m => m.SourceId)); // Same tracks, regardless of list order.
        Assert.Equal(new WorldPosition(10, 11, Map), second.Monsters[0].Position);
        Assert.All(second.Monsters, m => Assert.Equal(TrackSources.GameState, m.Sources));
        Assert.All(second.Monsters, m => Assert.Equal(1.0, m.Confidence));
    }

    [Fact]
    public void Velocity_IsComputedAndSmoothed()
    {
        using var tracker = Create(s => s.VelocitySmoothing = 0.5);
        _state.Publish(Now, Monster(1, 0, 0));
        tracker.Update();

        _time.Advance(TimeSpan.FromSeconds(1));
        _state.Publish(Now, Monster(1, 2, 0));
        var afterOne = tracker.Update().Monsters[0];

        _time.Advance(TimeSpan.FromSeconds(1));
        _state.Publish(Now, Monster(1, 4, 0));
        var afterTwo = tracker.Update().Monsters[0];

        Assert.Equal(new WorldVelocity(1, 0), afterOne.Velocity);  // 0.5 * 2 + 0.5 * 0
        Assert.Equal(new WorldVelocity(1.5, 0), afterTwo.Velocity); // 0.5 * 2 + 0.5 * 1
    }

    [Fact]
    public void MonsterGoneFromGameState_IsRemovedImmediately()
    {
        using var tracker = Create();
        _state.Publish(Now, Monster(1, 0, 0), Monster(2, 5, 5));
        tracker.Update();

        _state.Publish(Now, Monster(2, 5, 5));

        Assert.Equal([2L], tracker.Update().Monsters.Select(m => m.SourceId!.Value));
    }

    [Fact]
    public void UnavailableGameState_ClearsGameStateTracks()
    {
        using var tracker = Create();
        _state.Publish(Now, Monster(1, 0, 0));
        tracker.Update();

        _state.Publish(GameStateStatus.Unavailable, Now);

        Assert.Empty(tracker.Update().Monsters);
    }

    [Fact]
    public void DeadMonsters_StayTracked_AsNotAlive()
    {
        using var tracker = Create();
        _state.Publish(Now, Monster(1, 0, 0, hp: 0, alive: false));

        var monster = Assert.Single(tracker.Update().Monsters);

        Assert.False(monster.IsAlive);
        Assert.Equal(0, monster.HpRatio);
    }

    [Fact]
    public void Detection_NearAGameStateTrack_ConfirmsIt_WithoutMovingIt()
    {
        using var tracker = Create();
        _state.Publish(Now, Monster(1, 10, 10));
        _detector.Publish(Now, Seen(10.8, 10.4));

        var monster = Assert.Single(tracker.Update().Monsters);

        Assert.Equal(TrackSources.GameState | TrackSources.Visual, monster.Sources);
        Assert.Equal(new WorldPosition(10, 10, Map), monster.Position); // Memory stays authoritative.
    }

    [Fact]
    public void UnmatchedDetection_CreatesAVisualOnlyTrack_ThatFollowsLaterFrames()
    {
        using var tracker = Create();
        _detector.Publish(Now, Seen(50, 50, "Skeleton", 0.9));
        var created = Assert.Single(tracker.Update().Monsters);

        _time.Advance(TimeSpan.FromMilliseconds(500));
        _detector.Publish(Now, Seen(50.5, 50, "Skeleton", 0.93));
        var moved = Assert.Single(tracker.Update().Monsters);

        Assert.Null(created.SourceId);
        Assert.Equal("Skeleton", created.Name);
        Assert.Equal(TrackSources.Visual, created.Sources);
        Assert.Equal(created.TrackId, moved.TrackId);
        Assert.Equal(new WorldPosition(50.5, 50, Map), moved.Position);
        Assert.Equal(0.93, moved.Confidence);
        Assert.True(moved.Velocity.X > 0);
    }

    [Fact]
    public void VisualOnlyTrack_IsDroppedAfterTooManyMissedFrames()
    {
        using var tracker = Create(s => s.MaxMissedFrames = 2);
        _detector.Publish(Now, Seen(50, 50));
        tracker.Update();

        var counts = new List<int>();
        for (var frame = 0; frame < 3; frame++)
        {
            _detector.Publish(Now);
            counts.Add(tracker.Update().Monsters.Count);
        }

        Assert.Equal([1, 1, 0], counts);
    }

    [Fact]
    public void SameFrame_IsOnlyIncorporatedOnce()
    {
        using var tracker = Create(s => s.MaxMissedFrames = 0);
        _detector.Publish(Now, Seen(50, 50));
        tracker.Update();
        _detector.Publish(Now);

        tracker.Update();
        var afterRepeatedUpdates = tracker.Update();

        Assert.Empty(afterRepeatedUpdates.Monsters); // Missed exactly once (one new frame), then dropped.
    }

    [Fact]
    public void LabelMismatch_And_GateDistance_PreventAssociation()
    {
        using var tracker = Create(s => s.GateDistance = 2);
        _state.Publish(Now, Monster(1, 10, 10, "Orc"));
        _detector.Publish(Now, Seen(10.5, 10, "Skeleton"), Seen(14, 10, "Orc"));

        var monsters = tracker.Update().Monsters;

        Assert.Equal(3, monsters.Count); // The state orc, plus two new visual-only tracks.
        Assert.Equal(TrackSources.GameState, monsters.Single(m => m.SourceId == 1).Sources);
    }

    [Fact]
    public void LabelMatch_CanBeDisabled()
    {
        using var tracker = Create(s => s.RequireLabelMatch = false);
        _state.Publish(Now, Monster(1, 10, 10, "Orc"));
        _detector.Publish(Now, Seen(10.5, 10, "Unknown"));

        Assert.Single(tracker.Update().Monsters);
    }

    [Fact]
    public void Association_IsGreedyByDistance_AndDeterministic()
    {
        using var tracker = Create(s => s.GateDistance = 5);
        _state.Publish(Now, Monster(1, 0, 0), Monster(2, 3, 0));
        // Detection A at x=2 is 1 from track 2 and 2 from track 1; detection B at x=-1 is 1 from track 1.
        _detector.Publish(Now, Seen(2, 0), Seen(-1, 0));

        var monsters = tracker.Update().Monsters;

        Assert.Equal(2, monsters.Count);
        Assert.All(monsters, m => Assert.Equal(TrackSources.GameState | TrackSources.Visual, m.Sources));
    }

    [Fact]
    public void DetectionsWithoutWorldPosition_AreIgnored()
    {
        using var tracker = Create();
        _detector.Publish(Now, new MonsterDetection("Orc", new ScreenRectangle(0, 0, 5, 5), 0.9, null));

        Assert.Empty(tracker.Update().Monsters);
    }

    [Fact]
    public void VisualOnlyTracks_CanBeDisabled()
    {
        using var tracker = Create(s => s.IncludeVisualOnlyTracks = false);
        _detector.Publish(Now, Seen(1, 1));

        Assert.Empty(tracker.Update().Monsters);
    }

    [Fact]
    public void DifferentMaps_NeverAssociate()
    {
        using var tracker = Create();
        _state.Publish(Now, Monster(1, 10, 10));
        _detector.Publish(Now, new MonsterDetection("Orc", new ScreenRectangle(0, 0, 5, 5), 0.9, new WorldPosition(10, 10, Map + 1)));

        Assert.Equal(2, tracker.Update().Monsters.Count);
    }

    [Fact]
    public void Start_UpdatesOnInputEvents_AndStopUnsubscribes()
    {
        using var tracker = Create();
        var published = 0;
        tracker.Changed += (_, _) => published++;

        tracker.Start();
        Assert.True(_state.HasSubscribers && _detector.HasSubscribers);
        _state.Publish(Now, Monster(1, 0, 0));
        _detector.Publish(Now, Seen(30, 30));
        Assert.Equal(2, tracker.Current.Monsters.Count);
        Assert.Equal(2, published);

        tracker.Stop();
        Assert.False(_state.HasSubscribers || _detector.HasSubscribers);
        _state.Publish(Now);
        Assert.Equal(2, tracker.Current.Monsters.Count);
    }

    [Fact]
    public void Update_WithoutChanges_DoesNotPublish()
    {
        using var tracker = Create();
        _state.Publish(Now, Monster(1, 0, 0));
        var events = 0;
        tracker.Changed += (_, _) => events++;

        var first = tracker.Update();
        var second = tracker.Update();

        Assert.Same(first, second);
        Assert.Equal(1, events);
    }

    [Fact]
    public void Registration_ProvidesTrackerAndModule_AndValidatesSettings()
    {
        ServiceProvider Build(params (string Key, string Value)[] values)
        {
            var services = new ServiceCollection().AddLogging();
            services.AddSingleton<IGameStateProvider>(_state);
            services.AddSingleton<IMonsterDetector>(_detector);
            services.AddMonsterTracking(new ConfigurationBuilder()
                .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
                .Build());
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        }

        using (var provider = Build())
        {
            Assert.IsType<MonsterTracker>(provider.GetRequiredService<IMonsterTracker>());
            var module = Assert.Single(provider.GetServices<IApplicationModule>());
            Assert.Equal(("Monster Tracking", 600), (module.Name, module.Order));
        }

        using var invalid = Build(("Tracking:GateDistance", "-1"));
        Assert.Throws<OptionsValidationException>(() => invalid.GetRequiredService<IOptions<TrackingSettings>>().Value);
    }

    [Fact]
    public async Task Module_StartsAndStopsTheTracker()
    {
        using var tracker = Create();
        await using var module = new TrackingModule(tracker, Options.Create(new TrackingSettings()), _time, NullLogger<TrackingModule>.Instance);

        await module.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.True(_state.HasSubscribers);

        await module.ShutdownAsync(TestContext.Current.CancellationToken);
        Assert.False(_state.HasSubscribers);
    }

    // ---------------- Time-based ageing of visual-only tracks (correction C9) ----------------

    [Fact]
    public void VisualOnlyTrack_AgesOutByTime_EvenWithoutNewDetectionFrames()
    {
        using var tracker = Create(s => s.MaxVisualTrackAgeSeconds = 3);
        _detector.Publish(Now, Seen(50, 50));
        Assert.Single(tracker.Update().Monsters);

        _time.Advance(TimeSpan.FromSeconds(2.9));
        Assert.Single(tracker.Update().Monsters); // No new frame (detection stopped), but not old enough yet.

        _time.Advance(TimeSpan.FromSeconds(0.2));
        Assert.Empty(tracker.Update().Monsters);
    }

    [Fact]
    public void GameStateTracks_DoNotAgeByTime_AndConfirmedVisualTracksStay()
    {
        using var tracker = Create(s => s.MaxVisualTrackAgeSeconds = 1);
        _state.Publish(Now, Monster(1, 10, 10));
        _detector.Publish(Now, Seen(40, 40));
        tracker.Update();

        _time.Advance(TimeSpan.FromSeconds(0.8));
        _detector.Publish(Now, Seen(40.2, 40)); // Confirmed again in time.
        _time.Advance(TimeSpan.FromSeconds(0.8));
        var monsters = tracker.Update().Monsters;

        Assert.Equal(2, monsters.Count);
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(1L, Assert.Single(tracker.Update().Monsters).SourceId); // Only the game-state track remains.
    }

    [Fact]
    public async Task TheModulesAgeingTimer_RemovesStaleVisualTracks_WithoutAnyEvent()
    {
        var clock = TimeProvider.System;
        using var tracker = new MonsterTracker(_state, _detector, Options.Create(new TrackingSettings { MaxVisualTrackAgeSeconds = 0.2 }), clock, NullLogger<MonsterTracker>.Instance);
        await using var module = new TrackingModule(tracker, Options.Create(new TrackingSettings { AgeingIntervalMilliseconds = 50 }), clock, NullLogger<TrackingModule>.Instance);
        await module.InitializeAsync(TestContext.Current.CancellationToken);
        _detector.Publish(clock.GetUtcNow(), Seen(50, 50));
        Assert.Single(tracker.Current.Monsters);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (tracker.Current.Monsters.Count > 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The stale visual track was not aged out.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        await module.ShutdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Tracking:MaxVisualTrackAgeSeconds", "0")]
    [InlineData("Tracking:AgeingIntervalMilliseconds", "10")]
    public void InvalidAgeingSettings_AreRejected(string key, string value)
    {
        var settings = new TrackingSettings();
        if (key.EndsWith("Seconds", StringComparison.Ordinal))
        {
            settings.MaxVisualTrackAgeSeconds = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            settings.AgeingIntervalMilliseconds = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        Assert.True(new TrackingSettingsValidator().Validate(null, settings).Failed);
    }
}
