using LineageClassicHunter.Abstractions.Hunting;
using static LineageClassicHunter.Abstractions.Hunting.HuntingState;

namespace LineageClassicHunter.Hunting.Tests;

/// <summary>Every one of the 64 state pairs is checked against the documented table.</summary>
public sealed class HuntingTransitionsTests
{
    private static readonly HashSet<(HuntingState, HuntingState)> Documented =
    [
        (Idle, Searching), (Stopped, Searching),
        (Searching, Targeting), (Searching, Recovery),
        (Targeting, Attacking), (Targeting, Searching), (Targeting, Recovery),
        (Attacking, Recovery), (Attacking, Targeting), (Attacking, Searching),
        (Recovery, Searching), (Recovery, Targeting), (Recovery, Attacking),
        (Searching, Paused), (Targeting, Paused), (Attacking, Paused), (Recovery, Paused),
        (Paused, Searching), (Paused, Targeting), (Paused, Attacking), (Paused, Recovery),
        (Searching, Stopped), (Targeting, Stopped), (Attacking, Stopped), (Recovery, Stopped), (Paused, Stopped), (Error, Stopped),
        (Searching, Error), (Targeting, Error), (Attacking, Error), (Recovery, Error),
        (Error, Searching),
    ];

    public static TheoryData<HuntingState, HuntingState> AllPairs()
    {
        var data = new TheoryData<HuntingState, HuntingState>();
        foreach (var from in Enum.GetValues<HuntingState>())
        {
            foreach (var to in Enum.GetValues<HuntingState>())
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Transition_IsAllowedExactlyWhenDocumented(HuntingState from, HuntingState to)
    {
        Assert.Equal(Documented.Contains((from, to)), HuntingTransitions.IsAllowed(from, to));
    }

    [Fact]
    public void SpecTransitions_AreAllPresent()
    {
        // MASTER_DEVELOPMENT_SPECIFICATION.md §7.2
        Assert.True(HuntingTransitions.IsAllowed(Idle, Searching));
        Assert.True(HuntingTransitions.IsAllowed(Searching, Targeting));
        Assert.True(HuntingTransitions.IsAllowed(Targeting, Attacking));
        Assert.True(HuntingTransitions.IsAllowed(Attacking, Recovery));
        Assert.True(HuntingTransitions.IsAllowed(Recovery, Searching));
        foreach (var active in HuntingTransitions.ActiveStates)
        {
            Assert.True(HuntingTransitions.IsAllowed(active, Paused));
            Assert.True(HuntingTransitions.IsAllowed(Paused, active));
            Assert.True(HuntingTransitions.IsAllowed(active, Stopped));
            Assert.True(HuntingTransitions.IsAllowed(active, Error));
        }
    }

    [Theory]
    [InlineData(Searching, Attacking, new[] { Targeting, Attacking })]
    [InlineData(Searching, Targeting, new[] { Targeting })]
    [InlineData(Recovery, Attacking, new[] { Attacking })]
    [InlineData(Attacking, Attacking, new HuntingState[0])]
    public void Route_IsTheShortestPermittedPath(HuntingState from, HuntingState to, HuntingState[] expected)
    {
        Assert.Equal(expected, HuntingTransitions.Route(from, to));
    }

    [Fact]
    public void Route_NeverPassesThroughNonActiveStates()
    {
        Assert.Null(HuntingTransitions.Route(Searching, Idle));
        Assert.Null(HuntingTransitions.Route(Attacking, Paused));
    }
}
