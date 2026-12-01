namespace LineageClassicHunter.Abstractions.GameState;

/// <summary>
/// Module 4 (Game State Provider): the centralized game-state layer. Collects every registered
/// <see cref="IGameStateDataProvider"/> (process, memory, screen analysis), merges them by priority,
/// validates the result and publishes an immutable <see cref="GameState"/>.
/// </summary>
/// <remarks>
/// Depends only on provider interfaces. It never depends on a specific memory-reading or image-processing implementation.
/// </remarks>
public interface IGameStateProvider
{
    /// <summary>The latest published state.</summary>
    GameState Current { get; }

    /// <summary>Raised when a state with different content is published. May be raised on any thread.</summary>
    event EventHandler<GameStateChangedEventArgs>? Changed;

    /// <summary>Collects, merges and validates now; publishes if the content changed. Thread-safe.</summary>
    GameState Refresh();
}
