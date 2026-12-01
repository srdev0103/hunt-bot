using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Hunting.Configuration;
using LineageClassicHunter.Hunting.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Hunting.Tests;

public sealed class HuntingEngineTests
{
    private readonly FakeGameState _gameState = new();
    private readonly FakeTracker _tracker = new();
    private readonly ScriptedDecisionEngine _decisions = new();
    private readonly ManualTimeProvider _time = new();
    private readonly List<HuntingTransition> _transitions = [];
    private readonly List<HuntingCommand> _commands = [];

    private HuntingEngine Create(Action<HuntingSettings>? configure = null)
    {
        var settings = new HuntingSettings { GameUnavailableGraceSeconds = 5, ErrorRetryIntervalSeconds = 5, MaxRecoveryAttempts = 2, PostKillRecoverySeconds = 1 };
        configure?.Invoke(settings);
        var engine = new HuntingEngine(_gameState, _tracker, _decisions, Options.Create(settings), _time, NullLogger<HuntingEngine>.Instance, enableWorker: false);
        engine.Changed += (_, e) => _transitions.AddRange(e.Transitions);
        engine.CommandIssued += (_, e) => _commands.Add(e.Command);
        return engine;
    }

    private HuntingEngine Attacking(TrackedMonster target)
    {
        var engine = Create();
        _tracker.Set(target);
        _decisions.Always(DecisionAction.Attack, target);
        engine.Start();
        engine.Tick();
        Assert.Equal(HuntingState.Attacking, engine.Current.State);
        return engine;
    }

    private IEnumerable<(HuntingState, HuntingState)> Path() => _transitions.Select(t => (t.From, t.To));

    // ---------------- Lifecycle ----------------

    [Fact]
    public void StartsIdle_AndStartBeginsSearching()
    {
        using var engine = Create();
        Assert.Equal(HuntingState.Idle, engine.Current.State);

        var result = engine.Start();

        Assert.True(result.Accepted);
        Assert.Equal(HuntingState.Searching, engine.Current.State);
        Assert.Equal(_time.GetUtcNow(), engine.Current.Statistics.StartedAt);
        Assert.Equal([(HuntingState.Idle, HuntingState.Searching)], Path());
    }

    [Fact]
    public void DuplicateStart_IsRejected_AndChangesNothing()
    {
        using var engine = Create();
        engine.Start();
        var before = engine.Current;

        var result = engine.Start();

        Assert.False(result.Accepted);
        Assert.Same(before, engine.Current);
    }

    [Fact]
    public async Task InvalidCommands_AreRejected()
    {
        using var engine = Create();

        Assert.False(engine.Pause().Accepted);
        Assert.False(engine.Resume().Accepted);
        Assert.False((await engine.StopAsync(TestContext.Current.CancellationToken)).Accepted);
        Assert.Equal(HuntingState.Idle, engine.Current.State);
    }

    [Fact]
    public void Pause_PreservesTheState_HaltsInput_AndSuspendsDecisions()
    {
        using var engine = Attacking(Monsters.Orc());
        var calls = _decisions.Calls;

        var result = engine.Pause();
        engine.Tick();
        engine.Tick();

        Assert.True(result.Accepted);
        Assert.Equal(HuntingState.Paused, engine.Current.State);
        Assert.Equal(HuntingState.Attacking, engine.Current.ResumeState);
        Assert.Equal(HuntingCommandKind.Halt, _commands[^1].Kind);
        Assert.Equal(calls, _decisions.Calls);
    }

    [Fact]
    public void Resume_ReturnsToThePreviousActiveState_AndReEvaluates()
    {
        using var engine = Attacking(Monsters.Orc());
        engine.Pause();
        var calls = _decisions.Calls;

        var result = engine.Resume();

        Assert.True(result.Accepted);
        Assert.Equal(HuntingState.Attacking, engine.Current.State);
        Assert.Null(engine.Current.ResumeState);
        Assert.Equal(calls + 1, _decisions.Calls);
        Assert.Contains((HuntingState.Paused, HuntingState.Attacking), Path());
    }

    [Fact]
    public async Task Stop_FromActivePausedOrError_HaltsAndAllowsANewSession()
    {
        using var engine = Attacking(Monsters.Orc());

        Assert.True((await engine.StopAsync(TestContext.Current.CancellationToken)).Accepted);
        Assert.Equal(HuntingState.Stopped, engine.Current.State);
        Assert.Equal(HuntingCommandKind.Halt, _commands[^1].Kind);
        Assert.Null(engine.Current.Target);

        Assert.True(engine.Start().Accepted);
        engine.Pause();
        Assert.True((await engine.StopAsync(TestContext.Current.CancellationToken)).Accepted); // From Paused.

        engine.Start();
        _decisions.Throw = new InvalidOperationException("boom");
        engine.Tick();
        Assert.Equal(HuntingState.Error, engine.Current.State);
        Assert.True((await engine.StopAsync(TestContext.Current.CancellationToken)).Accepted); // From Error.
    }

    [Fact]
    public async Task NewSession_ResetsStatistics()
    {
        using var engine = Attacking(Monsters.Orc());
        _tracker.Set();
        engine.Tick(); // Kill.
        Assert.Equal(1, engine.Current.Statistics.Kills);

        await engine.StopAsync(TestContext.Current.CancellationToken);
        engine.Start();

        Assert.Equal(0, engine.Current.Statistics.Kills);
    }

    // ---------------- Behaviour coordination ----------------

    [Theory]
    [InlineData(DecisionAction.Search, HuntingState.Searching)]
    [InlineData(DecisionAction.Approach, HuntingState.Targeting)]
    [InlineData(DecisionAction.Attack, HuntingState.Attacking)]
    [InlineData(DecisionAction.Rest, HuntingState.Recovery)]
    [InlineData(DecisionAction.UseHealing, HuntingState.Recovery)]
    public void DecisionActions_MapToStates(DecisionAction action, HuntingState expected)
    {
        using var engine = Create();
        var target = action is DecisionAction.Approach or DecisionAction.Attack ? Monsters.Orc() : null;
        _tracker.Set(Monsters.Orc());
        _decisions.Always(action, target);
        engine.Start();

        engine.Tick();

        Assert.Equal(expected, engine.Current.State);
        Assert.Equal(action, engine.Current.LastCommand!.Action);
        Assert.Equal(HuntingCommandKind.Execute, engine.Current.LastCommand.Kind);
    }

    [Fact]
    public void TargetAlreadyInRange_GoesSearchingTargetingAttacking_InOneValidatedStep()
    {
        using var engine = Create();
        _tracker.Set(Monsters.Orc());
        _decisions.Always(DecisionAction.Attack, Monsters.Orc());
        engine.Start();
        _transitions.Clear();

        engine.Tick();

        Assert.Equal([(HuntingState.Searching, HuntingState.Targeting), (HuntingState.Targeting, HuntingState.Attacking)], Path());
        Assert.Equal(1, engine.Current.Statistics.TargetsAcquired);
    }

    [Fact]
    public void FullCycle_SearchApproachAttackKillRecoverSearch()
    {
        using var engine = Create();
        var orc = Monsters.Orc();
        engine.Start();

        _decisions.Always(DecisionAction.Search);
        engine.Tick();

        _tracker.Set(orc);
        _decisions.Always(DecisionAction.Approach, orc);
        engine.Tick();

        _decisions.Always(DecisionAction.Attack, orc);
        engine.Tick();

        _tracker.Set(); // The orc died and disappeared.
        _decisions.Always(DecisionAction.Search);
        engine.Tick();
        Assert.Equal(HuntingState.Recovery, engine.Current.State);
        Assert.StartsWith("Killed Orc", engine.Current.Reason, StringComparison.Ordinal);

        _time.Advance(1.5); // Post-kill recovery over.
        engine.Tick();

        Assert.Equal(HuntingState.Searching, engine.Current.State);
        Assert.Equal(1, engine.Current.Statistics.Kills);
        Assert.Equal(
        [
            (HuntingState.Idle, HuntingState.Searching),
            (HuntingState.Searching, HuntingState.Targeting),
            (HuntingState.Targeting, HuntingState.Attacking),
            (HuntingState.Attacking, HuntingState.Recovery),
            (HuntingState.Recovery, HuntingState.Searching),
        ],
        Path());
    }

    [Fact]
    public void DeadTargetStillTracked_CountsAsAKill()
    {
        using var engine = Attacking(Monsters.Orc());
        _tracker.Set(Monsters.Orc(alive: false));

        engine.Tick();

        Assert.Equal(1, engine.Current.Statistics.Kills);
        Assert.Equal(DecisionAction.Wait, engine.Current.LastCommand!.Action);
    }

    [Fact]
    public void PostKillRecovery_HoldsEvenIfANewTargetIsInRange_ButAllowsHealing()
    {
        using var engine = Attacking(Monsters.Orc(1));
        _tracker.Set(Monsters.Orc(2));
        _decisions.Always(DecisionAction.Attack, Monsters.Orc(2));
        engine.Tick(); // Kill of #1.

        _time.Advance(0.5);
        engine.Tick();
        Assert.Equal(HuntingState.Recovery, engine.Current.State);

        _decisions.Always(DecisionAction.UseHealing);
        engine.Tick();
        Assert.Equal(DecisionAction.UseHealing, engine.Current.LastCommand!.Action);

        _time.Advance(1);
        _decisions.Always(DecisionAction.Attack, Monsters.Orc(2));
        engine.Tick();
        Assert.Equal(HuntingState.Attacking, engine.Current.State); // Recovery → Attacking directly.
    }

    [Fact]
    public void RepeatedIdenticalDecisions_IssueOneCommand()
    {
        using var engine = Attacking(Monsters.Orc());
        var count = _commands.Count;

        engine.Tick();
        engine.Tick();

        Assert.Equal(count, _commands.Count);
    }

    // ---------------- Error handling and recovery ----------------

    [Fact]
    public void GameUnavailable_WaitsThroughTheGracePeriod_ThenErrors()
    {
        using var engine = Attacking(Monsters.Orc());
        _gameState.Current = FakeGameState.Unavailable();
        _decisions.Always(DecisionAction.Wait, reason: "Game state is unavailable.");

        engine.Tick();
        _time.Advance(4);
        engine.Tick();
        Assert.Equal(HuntingState.Attacking, engine.Current.State);
        Assert.StartsWith("Waiting:", engine.Current.Reason, StringComparison.Ordinal);

        _time.Advance(1.5);
        engine.Tick();
        Assert.Equal(HuntingState.Error, engine.Current.State);
        Assert.Equal(HuntingErrorKind.GameUnavailable, engine.Current.ErrorKind);
        Assert.Equal(HuntingCommandKind.Halt, _commands[^1].Kind);
    }

    [Fact]
    public void GameUnavailable_RecoversAutomatically_OnlyWhenTheGameIsBack()
    {
        using var engine = Attacking(Monsters.Orc());
        _gameState.Current = FakeGameState.Unavailable();
        _decisions.Always(DecisionAction.Wait);
        engine.Tick();
        _time.Advance(6);
        engine.Tick();
        Assert.Equal(HuntingState.Error, engine.Current.State);

        _time.Advance(10);
        engine.Tick();
        Assert.Equal(HuntingState.Error, engine.Current.State); // Still unavailable.

        _gameState.Current = FakeGameState.Ready();
        engine.Tick();
        Assert.Equal(HuntingState.Searching, engine.Current.State);
        Assert.Contains("attempt 1 of 2", engine.Current.Reason, StringComparison.Ordinal);
        Assert.Equal(HuntingErrorKind.None, engine.Current.ErrorKind);
    }

    [Fact]
    public void Fault_IsIsolated_RetriedAfterTheInterval_ThenStoppedWhenRetriesRunOut()
    {
        using var engine = Create(s => s.MaxRecoveryAttempts = 1);
        engine.Start();
        _decisions.Throw = new InvalidOperationException("decision failure");

        engine.Tick();
        Assert.Equal((HuntingState.Error, HuntingErrorKind.Fault), (engine.Current.State, engine.Current.ErrorKind));
        Assert.Contains("decision failure", engine.Current.Reason, StringComparison.Ordinal);

        _time.Advance(2);
        engine.Tick();
        Assert.Equal(HuntingState.Error, engine.Current.State); // Before the retry interval.

        _time.Advance(4);
        engine.Tick();
        Assert.Equal(HuntingState.Searching, engine.Current.State); // Attempt 1.

        engine.Tick(); // Still failing.
        _time.Advance(6);
        engine.Tick();
        Assert.Equal(HuntingState.Stopped, engine.Current.State);
        Assert.StartsWith("Stopped:", engine.Current.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void SuccessfulAttack_ResetsTheRecoveryAttempts()
    {
        using var engine = Create(s => s.MaxRecoveryAttempts = 1);
        engine.Start();
        _decisions.Throw = new InvalidOperationException("x");
        engine.Tick();
        _time.Advance(6);
        engine.Tick(); // Attempt 1 → Searching.

        _decisions.Throw = null;
        _tracker.Set(Monsters.Orc());
        _decisions.Always(DecisionAction.Attack, Monsters.Orc());
        engine.Tick(); // Attacking: resets attempts.

        _decisions.Throw = new InvalidOperationException("y");
        engine.Tick();
        _time.Advance(6);
        engine.Tick();
        Assert.Equal(HuntingState.Searching, engine.Current.State); // Allowed again, not Stopped.
    }

    [Fact]
    public void PlayerDeath_Errors_AndIsNeverRecoveredAutomatically()
    {
        using var engine = Attacking(Monsters.Orc());
        _gameState.Current = FakeGameState.Ready(hp: 0);
        _decisions.Always(DecisionAction.Wait, reason: "The player is dead.");

        engine.Tick();
        _time.Advance(60);
        engine.Tick();

        Assert.Equal((HuntingState.Error, HuntingErrorKind.PlayerDead), (engine.Current.State, engine.Current.ErrorKind));
    }

    [Fact]
    public void AutoRecover_CanBeDisabled()
    {
        using var engine = Create(s => s.AutoRecover = false);
        engine.Start();
        _decisions.Throw = new InvalidOperationException("x");
        engine.Tick();
        _decisions.Throw = null;

        _time.Advance(60);
        engine.Tick();

        Assert.Equal(HuntingState.Error, engine.Current.State);
    }

    // ---------------- Statistics and events ----------------

    [Fact]
    public void ActiveTime_ExcludesPausesAndErrors()
    {
        using var engine = Create();
        engine.Start();
        _time.Advance(10);
        engine.Pause();
        _time.Advance(5);
        engine.Resume();
        _time.Advance(3);

        Assert.Equal(TimeSpan.FromSeconds(13), engine.Current.Statistics.ActiveTimeAt(_time.GetUtcNow()));
    }

    [Fact]
    public void SubscriberException_DoesNotBreakTheEngine()
    {
        using var engine = Create();
        engine.Changed += (_, _) => throw new InvalidOperationException("subscriber");

        Assert.True(engine.Start().Accepted);
        Assert.Equal(HuntingState.Searching, engine.Current.State);
    }
}

public sealed class HuntingWorkerAndRegistrationTests
{
    [Fact]
    public async Task Worker_TicksWhileHunting_AndStopReleasesIt()
    {
        var decisions = new ScriptedDecisionEngine();
        var settings = Options.Create(new HuntingSettings { TickIntervalMilliseconds = 50 });
        using var engine = new HuntingEngine(new FakeGameState(), new FakeTracker(), decisions, settings, TimeProvider.System, NullLogger<HuntingEngine>.Instance);

        engine.Start();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (decisions.Calls < 3)
        {
            Assert.True(DateTime.UtcNow < deadline, "The worker did not tick.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        await engine.StopAsync(TestContext.Current.CancellationToken);
        var calls = decisions.Calls;
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Equal(calls, decisions.Calls);
    }

    [Fact]
    public async Task Module_StopsARunningHunt_OnShutdown()
    {
        var settings = Options.Create(new HuntingSettings());
        using var engine = new HuntingEngine(new FakeGameState(), new FakeTracker(), new ScriptedDecisionEngine(), settings, TimeProvider.System, NullLogger<HuntingEngine>.Instance, enableWorker: false);
        var module = new HuntingModule(engine);
        await module.InitializeAsync(TestContext.Current.CancellationToken);
        engine.Start();

        await module.ShutdownAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HuntingState.Stopped, engine.Current.State);
        Assert.Equal(("Hunting Engine", 800), (module.Name, module.Order));
    }

    [Fact]
    public void Registration_AndSettingsValidation()
    {
        ServiceProvider Build(params (string Key, string Value)[] values)
        {
            var services = new ServiceCollection().AddLogging();
            services.AddSingleton<IGameStateProvider>(new FakeGameState());
            services.AddSingleton<IMonsterTracker>(new FakeTracker());
            services.AddSingleton<IDecisionEngine>(new ScriptedDecisionEngine());
            services.AddHuntingEngine(new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build());
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        }

        using (var provider = Build())
        {
            Assert.IsType<HuntingEngine>(provider.GetRequiredService<IHuntingEngine>());
            Assert.Single(provider.GetServices<IApplicationModule>());
        }

        using var invalid = Build(("Hunting:TickIntervalMilliseconds", "1"));
        Assert.Throws<OptionsValidationException>(() => invalid.GetRequiredService<IOptions<HuntingSettings>>().Value);
    }
}
