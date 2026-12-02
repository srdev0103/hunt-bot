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
        _tracker.Set(Monsters.Orc(alive: false));
        engine.Tick(); // Kill.
        Assert.Equal(1, engine.Current.Statistics.ConfirmedKills);

        await engine.StopAsync(TestContext.Current.CancellationToken);
        engine.Start();

        Assert.Equal(HuntingStatistics.Empty with { StartedAt = engine.Current.Statistics.StartedAt, ActiveSince = engine.Current.Statistics.ActiveSince }, engine.Current.Statistics);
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

        _tracker.Set(Monsters.Orc(alive: false)); // The orc died.
        _decisions.Always(DecisionAction.Search);
        engine.Tick();
        Assert.Equal(HuntingState.Recovery, engine.Current.State);
        Assert.StartsWith("Killed Orc", engine.Current.Reason, StringComparison.Ordinal);

        _time.Advance(1.5); // Post-kill recovery over.
        engine.Tick();

        Assert.Equal(HuntingState.Searching, engine.Current.State);
        Assert.Equal((1, 0, 0), (engine.Current.Statistics.ConfirmedKills, engine.Current.Statistics.ProbableKills, engine.Current.Statistics.TargetsLost));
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

        Assert.Equal(1, engine.Current.Statistics.ConfirmedKills);
        Assert.Equal(DecisionAction.Wait, engine.Current.LastCommand!.Action);
    }

    [Fact]
    public void PostKillRecovery_HoldsEvenIfANewTargetIsInRange_ButAllowsHealing()
    {
        using var engine = Attacking(Monsters.Orc(1));
        _tracker.Set(Monsters.Orc(1, alive: false), Monsters.Orc(2));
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

    [Fact]
    public void IssuedCommands_CarryTheSequenceOfTheSnapshotThatIssuedThem()
    {
        using var engine = Create();
        _tracker.Set(Monsters.Orc());
        _decisions.Always(DecisionAction.Attack, Monsters.Orc());
        engine.Start();
        engine.Tick();
        var attack = _commands[^1];
        Assert.Equal(engine.Current.Sequence, attack.Sequence);

        engine.Pause();
        var halt = _commands[^1];
        Assert.Equal(HuntingCommandKind.Halt, halt.Kind);
        Assert.True(halt.Sequence > attack.Sequence);
        Assert.Same(halt, engine.Current.LastCommand);
    }

    // ---------------- Kill statistics: confirmed / probable / lost ----------------

    private (int Confirmed, int Probable, int Lost) Counts(HuntingEngine engine) =>
        (engine.Current.Statistics.ConfirmedKills, engine.Current.Statistics.ProbableKills, engine.Current.Statistics.TargetsLost);

    [Fact]
    public void SwitchingAwayFromALiveTarget_IsAbandoned_NotLostOrKilled()
    {
        using var engine = Create();
        var first = Monsters.Orc(1);
        var second = Monsters.Orc(2);
        _tracker.Set(first, second);
        engine.Start();
        _decisions.Always(DecisionAction.Attack, first);
        engine.Tick();
        engine.Tick(); // Kept: nothing ends.
        Assert.Equal(0, engine.Current.Statistics.TargetsAbandoned);

        _decisions.Always(DecisionAction.Attack, second, "Switched: a target scores 6 higher (margin 5).");
        engine.Tick();

        Assert.Equal((0, 0, 0), Counts(engine));
        Assert.Equal((1, 2), (engine.Current.Statistics.TargetsAbandoned, engine.Current.Statistics.TargetsAcquired));
    }

    [Fact]
    public void LeavingALiveTarget_WithoutAReplacement_IsAbandoned()
    {
        using var engine = Create();
        var orc = Monsters.Orc();
        _tracker.Set(orc);
        engine.Start();
        _decisions.Always(DecisionAction.Attack, orc);
        engine.Tick();

        _decisions.Always(DecisionAction.Search, null, "Target abandoned: no progress for 8 s.");
        engine.Tick();

        Assert.Equal((0, 0, 0), Counts(engine));
        Assert.Equal(1, engine.Current.Statistics.TargetsAbandoned);
    }

    [Fact]
    public void EveryEndedEngagement_IsCountedInExactlyOneCounter()
    {
        using var engine = Create();
        engine.Start();

        // 1: killed (confirmed).
        _tracker.Set(Monsters.Orc(1));
        _decisions.Always(DecisionAction.Attack, Monsters.Orc(1));
        engine.Tick();
        _tracker.Set(Monsters.Orc(1, alive: false));
        _decisions.Always(DecisionAction.Search);
        engine.Tick();
        _time.Advance(1.5);
        engine.Tick();

        // 2: switched away from (abandoned) to 3; 3 left without replacement (abandoned).
        _tracker.Set(Monsters.Orc(2), Monsters.Orc(3));
        _decisions.Always(DecisionAction.Attack, Monsters.Orc(2));
        engine.Tick();
        _decisions.Always(DecisionAction.Attack, Monsters.Orc(3));
        engine.Tick();
        _decisions.Always(DecisionAction.Search);
        engine.Tick();

        var s = engine.Current.Statistics;
        Assert.Equal((1, 0, 0, 2, 3), (s.ConfirmedKills, s.ProbableKills, s.TargetsLost, s.TargetsAbandoned, s.TargetsAcquired));
        Assert.Equal(s.TargetsAcquired, s.ConfirmedKills + s.ProbableKills + s.TargetsLost + s.TargetsAbandoned);
    }

    [Fact]
    public async Task StoppingDuringAFight_IsNotAnAbandonment()
    {
        using var engine = Create();
        var orc = Monsters.Orc();
        _tracker.Set(orc);
        engine.Start();
        _decisions.Always(DecisionAction.Attack, orc);
        engine.Tick();

        Assert.True((await engine.StopAsync(TestContext.Current.CancellationToken)).Accepted);

        Assert.Equal((0, 0, 0, 0), (engine.Current.Statistics.ConfirmedKills, engine.Current.Statistics.ProbableKills, engine.Current.Statistics.TargetsLost, engine.Current.Statistics.TargetsAbandoned));
    }

    [Fact]
    public void VanishedWhileAttacking_WithLowHp_IsAProbableKill_NeverAConfirmedOne()
    {
        using var engine = Attacking(Monsters.Orc(hp: 0.2));
        _tracker.Set();
        _decisions.Always(DecisionAction.Search);

        engine.Tick();

        Assert.Equal((0, 1, 0), Counts(engine));
        Assert.Equal(1, engine.Current.Statistics.EstimatedKills);
        Assert.Equal(HuntingState.Recovery, engine.Current.State); // Post-kill recovery also follows a probable kill.
        Assert.StartsWith("Probably killed Orc", engine.Current.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void VanishedWhileAttacking_WithUnknownHp_IsAProbableKill()
    {
        using var engine = Attacking(Monsters.Orc(hpUnknown: true));
        _tracker.Set();

        engine.Tick();

        Assert.Equal((0, 1, 0), Counts(engine));
    }

    [Fact]
    public void VanishedWhileAttacking_AtHighHp_IsLost_WithoutPostKillRecovery()
    {
        using var engine = Attacking(Monsters.Orc(hp: 0.9));
        _tracker.Set();
        _decisions.Always(DecisionAction.Search);

        engine.Tick();

        Assert.Equal((0, 0, 1), Counts(engine));
        Assert.Equal(HuntingState.Searching, engine.Current.State);
    }

    [Fact]
    public void TransientlyUnavailableGameState_DropsTheTarget_AsLost_NotAsAKill()
    {
        using var engine = Attacking(Monsters.Orc(hp: 0.1));
        _gameState.Current = FakeGameState.Unavailable();
        _tracker.Set(); // The tracker drops memory tracks while the game state is unavailable.
        _decisions.Always(DecisionAction.Wait);

        engine.Tick();

        Assert.Equal((0, 0, 1), Counts(engine));
        Assert.Equal(HuntingState.Attacking, engine.Current.State); // Still within the grace period; no kill, no recovery.
    }

    [Fact]
    public void GameStateUnavailable_BeforeTheTrackerDropsTheTarget_IsLost_ExactlyOnce()
    {
        using var engine = Attacking(Monsters.Orc(hp: 0.1));
        _gameState.Current = FakeGameState.Unavailable();
        _decisions.Always(DecisionAction.Wait); // Like the real engine: no game data, so it waits and drops its target.

        engine.Tick(); // The tracker has not removed the target yet (it reacts to the game-state event a moment later).
        Assert.Equal((0, 0, 1), Counts(engine));

        _tracker.Set();
        engine.Tick(); // Now it is gone too: not counted again.
        Assert.Equal((0, 0, 1), Counts(engine));

        _gameState.Current = FakeGameState.Ready();
        var orc = Monsters.Orc(hp: 0.1);
        _tracker.Set(orc);
        _decisions.Always(DecisionAction.Attack, orc);
        engine.Tick(); // The game is back: a new engagement, nothing counted.
        Assert.Equal((0, 0, 1), Counts(engine));
    }

    [Fact]
    public void VanishedOrDiedWhileApproaching_IsLost()
    {
        using var engine = Create();
        _tracker.Set(Monsters.Orc(1), Monsters.Orc(2));
        _decisions.Always(DecisionAction.Approach, Monsters.Orc(1));
        engine.Start();
        engine.Tick();
        Assert.Equal(HuntingState.Targeting, engine.Current.State);

        _tracker.Set(Monsters.Orc(2)); // #1 vanished.
        _decisions.Always(DecisionAction.Approach, Monsters.Orc(2));
        engine.Tick();
        _tracker.Set(Monsters.Orc(2, alive: false)); // #2 died, but we were not attacking it.
        engine.Tick();

        Assert.Equal((0, 0, 2), Counts(engine));
    }

    [Fact]
    public void SwitchingAwayFromALivingTarget_CountsNothing()
    {
        using var engine = Attacking(Monsters.Orc(1));
        _tracker.Set(Monsters.Orc(1), Monsters.Orc(2));
        _decisions.Always(DecisionAction.Attack, Monsters.Orc(2));

        engine.Tick();
        engine.Tick();

        Assert.Equal((0, 0, 0), Counts(engine));
    }

    [Fact]
    public void TargetGoneDuringAPause_IsLost_OnResume()
    {
        using var engine = Attacking(Monsters.Orc(hp: 0.1));
        engine.Pause();
        _tracker.Set();

        engine.Resume(); // Re-evaluates at once.

        Assert.Equal((0, 0, 1), Counts(engine));
    }

    [Fact]
    public void EachEngagementCountsInExactlyOneStatistic()
    {
        using var engine = Create();
        engine.Start();

        void Engage(TrackedMonster target)
        {
            _tracker.Set(target);
            _decisions.Always(DecisionAction.Attack, target);
            engine.Tick();
            Assert.Equal(HuntingState.Attacking, engine.Current.State);
        }

        void End(params TrackedMonster[] remaining)
        {
            _tracker.Set(remaining);
            _decisions.Always(DecisionAction.Search);
            engine.Tick();
            _time.Advance(2); // Past post-kill recovery.
            engine.Tick();
        }

        Engage(Monsters.Orc(1));
        End(Monsters.Orc(1, alive: false)); // Confirmed.
        Engage(Monsters.Orc(2, hp: 0.3));
        End(); // Probable.
        Engage(Monsters.Orc(3, hp: 1.0));
        End(); // Lost.

        Assert.Equal((1, 1, 1), Counts(engine));
        Assert.Equal(2, engine.Current.Statistics.EstimatedKills);
    }

    [Fact]
    public void VanishedKillMaxHpRatio_IsConfigurable()
    {
        using var engine = Create(s => s.VanishedKillMaxHpRatio = 0.9);
        var orc = Monsters.Orc(hp: 0.8);
        _tracker.Set(orc);
        _decisions.Always(DecisionAction.Attack, orc);
        engine.Start();
        engine.Tick();

        _tracker.Set();
        engine.Tick();

        Assert.Equal((0, 1, 0), Counts(engine));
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

        using var invalidRatio = Build(("Hunting:VanishedKillMaxHpRatio", "1.5"));
        Assert.Throws<OptionsValidationException>(() => invalidRatio.GetRequiredService<IOptions<HuntingSettings>>().Value);

        using var defaults = Build();
        Assert.Equal(0.5, defaults.GetRequiredService<IOptions<HuntingSettings>>().Value.VanishedKillMaxHpRatio);
    }
}
