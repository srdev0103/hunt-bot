using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.GameStateProvider.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.GameStateProvider.Tests;

/// <summary>
/// Visual state verification (correction C8): memory compared with the screen using the providers' own (raw)
/// contributions before the merge, debounced over several refreshes, reported as a warning.
/// </summary>
public sealed class VisualVerificationTests
{
    private static readonly WorldPosition Here = new(10, 20, 1);

    private readonly ManualTimeProvider _time = new();
    private readonly StubProvider _process = new("Process", GameDataSourceKind.Process, 100);
    private readonly StubProvider _memory = new("Memory", GameDataSourceKind.Memory, 200);
    private readonly StubProvider _screen = new("Screen", GameDataSourceKind.ScreenAnalysis, 50);

    public VisualVerificationTests()
    {
        _process.OnCollect = () => new GameStateContribution("Process", GameDataSourceKind.Process, true, StubProvider.RunningClient, null, null, [], null);
        Memory(800, 1000);
        Screen(80);
    }

    private void Memory(int? hp, int? maxHp) =>
        _memory.OnCollect = () => new GameStateContribution("Memory", GameDataSourceKind.Memory, true, null, new PlayerState { Hp = hp, MaxHp = maxHp, Position = Here }, null, [], null);

    private void Screen(int? hpPercent) =>
        _screen.OnCollect = () => new GameStateContribution("Screen", GameDataSourceKind.ScreenAnalysis, true, null,
            new PlayerState { Hp = hpPercent, MaxHp = hpPercent is null ? null : 100 }, null, [], null);

    private GameStateManager Create(int consecutive = 5, double tolerance = 0.10) => new(
        [_process, _memory, _screen], _time, NullLogger<GameStateManager>.Instance,
        Options.Create(new GameStateSettings { VisualVerification = new VisualVerificationSettings { ConsecutiveMismatches = consecutive, RatioTolerance = tolerance } }));

    private static GameState RefreshTimes(GameStateManager manager, int times)
    {
        var state = manager.Current;
        for (var i = 0; i < times; i++)
        {
            state = manager.Refresh();
        }

        return state;
    }

    [Fact]
    public void Agreement_WithinTheTolerance_IsVerified()
    {
        Screen(73); // Memory 80 %, screen 73 %: within 10 %.

        var state = Create().Refresh();

        Assert.Equal(VerificationStatus.Verified, state.Verification.Hp.Status);
        Assert.Equal("memory 80% vs screen 73%", state.Verification.Hp.Detail);
        Assert.Equal(VerificationStatus.Verified, state.Verification.Alive.Status);
        Assert.Equal(VerificationStatus.NotPossible, state.Verification.Mp.Status); // Neither supplies MP.
        Assert.Equal(VerificationStatus.Verified, state.Verification.Overall);
    }

    [Fact]
    public void ItComparesTheRawScreenValue_NotTheMergedOne()
    {
        // Memory 80 % wins the merge; a comparison with merged values would always agree. The raw screen says 35 %.
        Screen(35);
        var manager = Create();

        var state = RefreshTimes(manager, 5);

        Assert.Equal((800, 1000), (state.Player.Hp, state.Player.MaxHp)); // Merged: memory.
        Assert.Equal(VerificationStatus.Mismatch, state.Verification.Hp.Status);
        Assert.Equal("memory 80% vs screen 35%", state.Verification.Hp.Detail);
    }

    [Fact]
    public void MemoryHpWithoutMaxHp_IsNotPossible_NotTriviallyVerified()
    {
        // The merge uses the screen pair here (C7), so merged HP equals the screen's; verification must not "agree" with itself.
        Memory(800, null);
        Screen(35);

        var state = Create().Refresh();

        Assert.Equal((35, 100), (state.Player.Hp, state.Player.MaxHp));
        Assert.Equal(VerificationStatus.NotPossible, state.Verification.Hp.Status);
        Assert.Equal("no memory value", state.Verification.Hp.Detail);
    }

    [Fact]
    public void AnImplausibleMemoryPair_IsNotPossible()
    {
        Memory(800, 0);

        var state = Create().Refresh();

        Assert.Equal(VerificationStatus.NotPossible, state.Verification.Hp.Status);
    }

    [Fact]
    public void OnlyOneSource_IsNotPossible()
    {
        Screen(null);

        var state = Create().Refresh();

        Assert.Equal(VerificationStatus.NotPossible, state.Verification.Overall);
        Assert.Equal("no screen value", state.Verification.Hp.Detail);
    }

    [Fact]
    public void AMismatch_IsReportedOnlyAfterTheConfiguredConsecutiveRefreshes_AndClearsWhenTheyAgreeAgain()
    {
        var manager = Create(consecutive: 5);
        Assert.Equal(VerificationStatus.Verified, manager.Refresh().Verification.Hp.Status);

        Screen(35);
        var fourth = RefreshTimes(manager, 4);
        Assert.Equal(VerificationStatus.Verified, fourth.Verification.Hp.Status); // Not persistent yet: keeps its status.
        Assert.DoesNotContain(fourth.Issues, i => i.Subject.StartsWith("Verification.", StringComparison.Ordinal));

        var fifth = manager.Refresh();
        Assert.Equal(VerificationStatus.Mismatch, fifth.Verification.Hp.Status);
        var warning = Assert.Single(fifth.Issues, i => i.Subject == "Verification.Player.Hp");
        Assert.Equal(ValidationSeverity.Warning, warning.Severity);
        Assert.Contains("check the Player.Hp offset", warning.Message, StringComparison.Ordinal);
        Assert.Equal(GameStateStatus.Ready, fifth.Status); // A warning: the state stays usable.

        Screen(80);
        var agreed = manager.Refresh();
        Assert.Equal(VerificationStatus.Verified, agreed.Verification.Hp.Status);
        Assert.DoesNotContain(agreed.Issues, i => i.Subject.StartsWith("Verification.", StringComparison.Ordinal));
    }

    [Fact]
    public void MemorySaysAlive_ScreenShowsDead_IsAnAliveMismatch()
    {
        Screen(0); // The screen's death indicator supplies HP 0.
        var state = RefreshTimes(Create(consecutive: 1), 1);

        Assert.Equal(VerificationStatus.Mismatch, state.Verification.Alive.Status);
        Assert.Equal("memory alive vs screen dead", state.Verification.Alive.Detail);
    }

    [Fact]
    public void TheVerificationIsStateContent_AChangePublishesANewState()
    {
        var manager = Create(consecutive: 2);
        var first = manager.Refresh();

        Screen(35);
        manager.Refresh(); // First disagreement: verification unchanged, but the screen provider's data changed anyway.
        var mismatch = manager.Refresh();

        Assert.NotEqual(first.Verification, mismatch.Verification);
        Assert.False(mismatch.HasSameContent(first));
    }

    [Theory]
    [InlineData("GameState:VisualVerification:RatioTolerance", "1.5")]
    [InlineData("GameState:VisualVerification:ConsecutiveMismatches", "0")]
    public void InvalidVerificationSettings_AreRejected(string key, string value)
    {
        var settings = new GameStateSettings();
        if (key.EndsWith("RatioTolerance", StringComparison.Ordinal))
        {
            settings.VisualVerification.RatioTolerance = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            settings.VisualVerification.ConsecutiveMismatches = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        var result = new GameStateSettingsValidator().Validate(null, settings);

        Assert.True(result.Failed);
        Assert.Contains("VisualVerification", result.FailureMessage, StringComparison.Ordinal);
    }
}
