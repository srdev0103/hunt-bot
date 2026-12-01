using LineageClassicHunter.Abstractions.Hunting;

namespace LineageClassicHunter.Hunting;

/// <summary>
/// The complete set of permitted hunting state transitions (see docs/architecture.md, "Hunting Engine").
/// Everything not listed is rejected.
/// </summary>
internal static class HuntingTransitions
{
    public static readonly IReadOnlyList<HuntingState> ActiveStates =
        [HuntingState.Searching, HuntingState.Targeting, HuntingState.Attacking, HuntingState.Recovery];

    private static readonly HashSet<(HuntingState From, HuntingState To)> Allowed = Build();

    public static bool IsActive(HuntingState state) => ActiveStates.Contains(state);

    public static bool IsAllowed(HuntingState from, HuntingState to) => Allowed.Contains((from, to));

    /// <summary>
    /// Shortest sequence of permitted states leading from <paramref name="from"/> to <paramref name="to"/> through
    /// active states only (e.g. Searching → Targeting → Attacking). Empty when <paramref name="from"/> equals
    /// <paramref name="to"/>; null when unreachable.
    /// </summary>
    public static IReadOnlyList<HuntingState>? Route(HuntingState from, HuntingState to)
    {
        if (from == to)
        {
            return [];
        }

        var previous = new Dictionary<HuntingState, HuntingState>();
        var queue = new Queue<HuntingState>([from]);
        while (queue.Count > 0)
        {
            var state = queue.Dequeue();
            foreach (var next in ActiveStates.Where(n => IsAllowed(state, n) && n != from && !previous.ContainsKey(n)))
            {
                previous[next] = state;
                if (next == to)
                {
                    var path = new List<HuntingState> { to };
                    for (var step = state; step != from; step = previous[step])
                    {
                        path.Insert(0, step);
                    }

                    return path;
                }

                queue.Enqueue(next);
            }
        }

        return null;
    }

    private static HashSet<(HuntingState, HuntingState)> Build()
    {
        var allowed = new HashSet<(HuntingState, HuntingState)>
        {
            // Lifecycle.
            (HuntingState.Idle, HuntingState.Searching),
            (HuntingState.Stopped, HuntingState.Searching),

            // Hunting cycle (spec §7.2 plus the transitions it implies: losing targets, mid-fight recovery).
            (HuntingState.Searching, HuntingState.Targeting),
            (HuntingState.Searching, HuntingState.Recovery),
            (HuntingState.Targeting, HuntingState.Attacking),
            (HuntingState.Targeting, HuntingState.Searching),
            (HuntingState.Targeting, HuntingState.Recovery),
            (HuntingState.Attacking, HuntingState.Recovery),
            (HuntingState.Attacking, HuntingState.Targeting),
            (HuntingState.Attacking, HuntingState.Searching),
            (HuntingState.Recovery, HuntingState.Searching),
            (HuntingState.Recovery, HuntingState.Targeting),
            (HuntingState.Recovery, HuntingState.Attacking),

            // Leaving Paused / Error.
            (HuntingState.Paused, HuntingState.Stopped),
            (HuntingState.Error, HuntingState.Stopped),
            (HuntingState.Error, HuntingState.Searching),
        };

        foreach (var active in ActiveStates)
        {
            allowed.Add((active, HuntingState.Paused));
            allowed.Add((active, HuntingState.Stopped));
            allowed.Add((active, HuntingState.Error));
            allowed.Add((HuntingState.Paused, active)); // Resume (the engine also checks it is the paused-from state).
        }

        return allowed;
    }
}
