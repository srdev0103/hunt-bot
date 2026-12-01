namespace LineageClassicHunter.Abstractions.GameState;

/// <summary>
/// Module 4 (Game State Provider): the centralized game-state layer that aggregates
/// process-, memory- and screen-analysis-based data providers.
/// </summary>
/// <remarks>
/// PROVISIONAL (Phase 1): members and game state models are defined in Phase 4 (Game State Foundation).
/// Must not depend on a specific memory-reading or image-processing implementation.
/// No implementation exists in Phase 1.
/// </remarks>
public interface IGameStateProvider;
