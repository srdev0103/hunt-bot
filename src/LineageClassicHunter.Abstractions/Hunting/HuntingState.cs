namespace LineageClassicHunter.Abstractions.Hunting;

/// <summary>
/// The hunting states required by the master specification (section 7.1).
/// </summary>
/// <remarks>
/// Phase 1 defines the state set only. Transition rules and the state machine
/// that enforces them are implemented in Phase 7 (Hunting Engine).
/// </remarks>
public enum HuntingState
{
    Idle = 0,
    Searching,
    Targeting,
    Attacking,
    Recovery,
    Paused,
    Stopped,
    Error,
}
