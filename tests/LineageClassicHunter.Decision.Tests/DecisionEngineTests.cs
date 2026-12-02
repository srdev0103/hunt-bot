using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Decision.Configuration;
using LineageClassicHunter.Decision.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static LineageClassicHunter.Decision.Tests.World;

using GameStateModel = LineageClassicHunter.Abstractions.GameState.GameState;

namespace LineageClassicHunter.Decision.Tests;

public sealed class DecisionEngineTests
{
    private static DecisionEngine Create(Action<DecisionSettings>? configure = null)
    {
        var settings = Settings(configure);
        return new DecisionEngine(new TargetSelector(settings), settings);
    }

    private static DecisionResult Decide(DecisionEngine engine, GameStateModel state, TrackingSnapshot tracking, DecisionMemory? memory = null, DateTimeOffset? now = null) =>
        engine.Decide(new DecisionContext(state, tracking, memory ?? DecisionMemory.Empty, now ?? T0));

    [Fact]
    public void Unavailable_Waits()
    {
        var result = Decide(Create(), State(status: GameStateStatus.Unavailable), Tracking(Monster(1, 101, 100)));

        Assert.Equal(DecisionAction.Wait, result.Action);
        Assert.Contains("unavailable", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownPlayerPosition_Waits()
    {
        var state = State() with { Player = new PlayerState { Hp = 10, MaxHp = 10 } };

        Assert.Equal(DecisionAction.Wait, Decide(Create(), state, Tracking()).Action);
    }

    [Fact]
    public void DeadPlayer_Waits_AndDropsTheTarget()
    {
        var memory = DecisionMemory.Empty with { Target = new TargetLock(1, T0, 1, 1, T0) };

        var result = Decide(Create(), State(hp: 0), Tracking(Monster(1, 101, 100)), memory);

        Assert.Equal(DecisionAction.Wait, result.Action);
        Assert.Equal(TargetChange.Lost, result.TargetChange);
        Assert.Null(result.NextMemory.Target);
    }

    [Fact]
    public void TargetInRange_Attacks()
    {
        var result = Decide(Create(), State(), Tracking(Monster(1, 101, 101)));

        Assert.Equal(DecisionAction.Attack, result.Action);
        Assert.Equal(1, result.Target!.TrackId);
        Assert.Equal(1, result.NextMemory.Target!.TrackId);
    }

    [Fact]
    public void TargetFarAway_Approaches()
    {
        var result = Decide(Create(), State(), Tracking(Monster(1, 106, 100)));

        Assert.Equal(DecisionAction.Approach, result.Action);
        Assert.Equal(6, result.TargetDistance);
    }

    [Fact]
    public void NoTarget_Searches()
    {
        Assert.Equal(DecisionAction.Search, Decide(Create(), State(), Tracking()).Action);
    }

    [Fact]
    public void LowHp_Heals_EvenInCombat_ThenRespectsTheCooldown()
    {
        var engine = Create(s => s.HealingCooldownSeconds = 3);
        var tracking = Tracking(Monster(1, 101, 100));
        var engaged = Decide(engine, State(), tracking).NextMemory;

        var heal = Decide(engine, State(hp: 400), tracking, engaged, T0.AddSeconds(1));
        var duringCooldown = Decide(engine, State(hp: 400), tracking, heal.NextMemory, T0.AddSeconds(2));
        var afterCooldown = Decide(engine, State(hp: 400), tracking, duringCooldown.NextMemory, T0.AddSeconds(4.5));

        Assert.Equal(DecisionAction.UseHealing, heal.Action);
        Assert.Equal(1, heal.NextMemory.Target!.TrackId); // The fight continues afterwards.
        Assert.Equal(DecisionAction.Attack, duringCooldown.Action); // Engaged: keeps fighting rather than resting.
        Assert.Equal(DecisionAction.UseHealing, afterCooldown.Action);
    }

    [Fact]
    public void NotEngaged_AndLowHp_Rests_UntilRecovered()
    {
        var engine = Create();
        TrackingSnapshot At(double seconds) => Tracking(Monster(1, 101, 100, lastSeen: T0.AddSeconds(seconds)));

        var rest = Decide(engine, State(hp: 550), At(0));
        var stillResting = Decide(engine, State(hp: 850), At(10), rest.NextMemory, T0.AddSeconds(10));
        var recovered = Decide(engine, State(hp: 920), At(20), stillResting.NextMemory, T0.AddSeconds(20));

        Assert.Equal(DecisionAction.Rest, rest.Action);
        Assert.Null(rest.NextMemory.Target); // No new target is acquired while resting.
        Assert.True(rest.NextMemory.IsResting);
        Assert.Equal(DecisionAction.Rest, stillResting.Action); // Above RestHpRatio, below RestUntilHpRatio.
        Assert.Equal(DecisionAction.Attack, recovered.Action);
        Assert.False(recovered.NextMemory.IsResting);
    }

    [Fact]
    public void LowMp_Rests()
    {
        var result = Decide(Create(), State(mp: 30), Tracking());

        Assert.Equal(DecisionAction.Rest, result.Action);
        Assert.Contains("MP", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Engaged_AndLowHp_KeepsFighting_InsteadOfResting()
    {
        var engine = Create();
        var tracking = Tracking(Monster(1, 101, 100));
        var engaged = Decide(engine, State(), tracking).NextMemory;

        var result = Decide(engine, State(hp: 550), tracking, engaged, T0.AddSeconds(1));

        Assert.Equal(DecisionAction.Attack, result.Action);
    }

    [Fact]
    public void FullHuntSequence_AcquireApproachAttackSwitchSearch()
    {
        var engine = Create();
        var memory = DecisionMemory.Empty;
        var actions = new List<(DecisionAction, long?, TargetChange)>();

        void Step(double seconds, params TrackedMonster[] monsters)
        {
            var now = T0.AddSeconds(seconds);
            var result = Decide(engine, State(), new TrackingSnapshot(1, now, [.. monsters.Select(m => m with { LastSeen = now })]), memory, now);
            memory = result.NextMemory;
            actions.Add((result.Action, result.Target?.TrackId, result.TargetChange));
        }

        Step(0, Monster(1, 105, 100), Monster(2, 109, 100));             // acquire #1, approach
        Step(1, Monster(1, 101, 100), Monster(2, 109, 100));             // in range: attack
        Step(2, Monster(1, 101, 100, hp: 0.4), Monster(2, 109, 100));    // keep attacking
        Step(3, Monster(1, 101, 100, hp: 0, alive: false), Monster(2, 109, 100)); // #1 dies → switch to #2, approach
        Step(4);                                                          // nothing left → search

        Assert.Equal(
        [
            (DecisionAction.Approach, 1L, TargetChange.Acquired),
            (DecisionAction.Attack, 1L, TargetChange.Kept),
            (DecisionAction.Attack, 1L, TargetChange.Kept),
            (DecisionAction.Approach, 2L, TargetChange.Switched),
            (DecisionAction.Search, null, TargetChange.Lost),
        ],
        actions);
    }

    [Fact]
    public void SameContext_AlwaysGivesTheSameDecision()
    {
        var engine = Create();
        var context = new DecisionContext(State(hp: 700), Tracking(Monster(1, 104, 100), Monster(2, 100, 106, "Skeleton")), DecisionMemory.Empty, T0);

        var first = engine.Decide(context);
        var second = engine.Decide(context);

        Assert.Equal((first.Action, first.Target, first.Reason, first.NextMemory), (second.Action, second.Target, second.Reason, second.NextMemory));
    }
}

internal sealed class FakeGameStateProvider : IGameStateProvider
{
    public GameStateModel Current { get; private set; } = GameStateModel.Initial;

    public event EventHandler<GameStateChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(GameStateModel state)
    {
        var previous = Current;
        Current = state;
        Changed?.Invoke(this, new GameStateChangedEventArgs(previous, state));
    }

    public GameStateModel Refresh() => Current;
}

internal sealed class FakeTracker : IMonsterTracker
{
    public TrackingSnapshot Current { get; private set; } = TrackingSnapshot.Initial;

    public event EventHandler<TrackingChangedEventArgs>? Changed;

    public bool HasSubscribers => Changed is not null;

    public void Publish(TrackingSnapshot snapshot)
    {
        var previous = Current;
        Current = snapshot;
        Changed?.Invoke(this, new TrackingChangedEventArgs(previous, snapshot));
    }

    public TrackingSnapshot Update() => Current;
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class DecisionAdvisorTests
{
    private readonly FakeGameStateProvider _state = new();
    private readonly FakeTracker _tracker = new();
    private readonly FixedTimeProvider _time = new(T0);

    private DecisionAdvisor Create()
    {
        var settings = Settings();
        return new DecisionAdvisor(_state, _tracker, new DecisionEngine(new TargetSelector(settings), settings), _time, NullLogger<DecisionAdvisor>.Instance);
    }

    [Fact]
    public void Start_EvaluatesOnInputChanges_AndKeepsMemoryBetweenEvaluations()
    {
        using var advisor = Create();
        var published = new List<DecisionSnapshot>();
        advisor.Changed += (_, e) => published.Add(e.Current);

        advisor.Start();
        _state.Publish(State());
        _tracker.Publish(Tracking(Monster(1, 101, 100)));
        _time.Now = T0.AddSeconds(1);
        _tracker.Publish(Tracking(Monster(1, 101, 100, hp: 0.5)) with { Sequence = 2 });

        Assert.Equal(DecisionAction.Attack, advisor.Current.Result!.Action);
        Assert.Equal(TargetChange.Kept, advisor.Current.Result.TargetChange); // Memory carried the lock forward.
        Assert.Contains(published, p => p.Result!.Action == DecisionAction.Attack);
    }

    [Fact]
    public void IdenticalRecommendations_AreNotRepublished()
    {
        using var advisor = Create();
        _state.Publish(State());
        var events = 0;
        advisor.Changed += (_, _) => events++;

        advisor.Evaluate();
        advisor.Evaluate();

        Assert.Equal(1, events);
        Assert.Equal(DecisionAction.Search, advisor.Current.Result!.Action);
    }

    [Fact]
    public void Stop_Unsubscribes()
    {
        using var advisor = Create();
        advisor.Start();
        Assert.True(_state.HasSubscribers && _tracker.HasSubscribers);

        advisor.Stop();

        Assert.False(_state.HasSubscribers || _tracker.HasSubscribers);
    }

    [Fact]
    public async Task Module_StartsAndStopsTheAdvisor()
    {
        using var advisor = Create();
        var module = new DecisionModule(advisor);

        await module.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.True(_tracker.HasSubscribers);
        await module.ShutdownAsync(TestContext.Current.CancellationToken);
        Assert.False(_tracker.HasSubscribers);
        Assert.Equal(("Decision Engine", 700), (module.Name, module.Order));
    }
}

public sealed class DecisionRegistrationTests
{
    [Fact]
    public void AddDecisionEngine_RegistersEverything()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IGameStateProvider>(new FakeGameStateProvider());
        services.AddSingleton<IMonsterTracker>(new FakeTracker());
        services.AddDecisionEngine(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.IsType<TargetSelector>(provider.GetRequiredService<ITargetSelector>());
        Assert.IsType<DecisionEngine>(provider.GetRequiredService<IDecisionEngine>());
        Assert.IsType<DecisionAdvisor>(provider.GetRequiredService<IDecisionAdvisor>());
        Assert.Single(provider.GetServices<IApplicationModule>());
    }

    [Theory]
    [InlineData("Decision:AttackRange", "0")]
    [InlineData("Decision:MaxTargetDistance", "0.5")]
    [InlineData("Decision:LeashDistance", "5")]
    [InlineData("Decision:HealHpRatio", "1.5")]
    [InlineData("Decision:RestUntilHpRatio", "0.1")]
    [InlineData("Decision:MinVisualConfidence", "-1")]
    [InlineData("Decision:SwitchMargin", "-1")]
    [InlineData("Decision:UnknownHpAttackTimeoutSeconds", "-1")]
    [InlineData("Decision:ProgressHpRatio", "-0.1")]
    [InlineData("Decision:ProgressHpRatio", "1")]
    [InlineData("Decision:NetProgressTimeoutSeconds", "-1")]
    public void InvalidSettings_FailOnResolve(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        using var provider = new ServiceCollection().AddDecisionEngine(configuration).BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<DecisionSettings>>().Value);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("300", 300)]
    public void UnknownHpAttackTimeout_IsConfigurable_AndZeroIsAllowed(string value, double expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Decision:UnknownHpAttackTimeoutSeconds"] = value })
            .Build();
        using var provider = new ServiceCollection().AddDecisionEngine(configuration).BuildServiceProvider();

        Assert.Equal(expected, provider.GetRequiredService<IOptions<DecisionSettings>>().Value.UnknownHpAttackTimeoutSeconds);
    }

    [Fact]
    public void UnknownHpAttackTimeout_DefaultsTo60Seconds()
    {
        Assert.Equal(60, new DecisionSettings().UnknownHpAttackTimeoutSeconds);
    }

    [Fact]
    public void ProgressHpRatio_AndNetProgressTimeout_HaveTheirDefaults()
    {
        var settings = new DecisionSettings();

        Assert.Equal((0.02, 24.0), (settings.ProgressHpRatio, settings.NetProgressTimeoutSeconds));
    }
}
