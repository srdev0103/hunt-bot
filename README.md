# Lineage Classic Hunter

A modular Windows desktop application (C# / .NET 10 / WPF) for Lineage Classic hunting automation.
Requirements: [MASTER_DEVELOPMENT_SPECIFICATION.md](MASTER_DEVELOPMENT_SPECIFICATION.md).
Architecture and rules: [docs/architecture.md](docs/architecture.md).

## Current status: Phase 7 (Hunting Engine) complete

| Area                                                                            | Status                                               |
| ------------------------------------------------------------------------------- | ---------------------------------------------------- |
| Phase 1: solution, WPF, DI, Application Manager, logging, dashboard, tests      | Done                                                 |
| Phase 2: game process identification, window tracking, status reporting         | Done (configuration-driven)                          |
| Phase 3: read-only memory sessions, pointer paths, field reading and validation | Done (layout is configuration-driven)                |
| Phase 3: memory analytics (value/next scan, signatures, pointers, snap/diff)    | Done (`memlab.exe`)                                  |
| Phase 4: centralized game state (providers, merge, validation, status)          | Done                                                 |
| Phase 4: mock data provider (deterministic simulation)                          | Done (opt-in: `GameState:DataSource = Simulation`)   |
| Memory collections (monster lists from memory) → game state monsters            | Done (`MemoryInspection:Collections`, `memlab array`) |
| Phase 5: OpenCV detection (capture, template matching, world projection)        | Done (needs templates in `Detection:Templates`)      |
| Phase 5: monster tracking (memory + visual fusion, identity, velocity)          | Done                                                 |
| Phase 6: rule-based decisions (target selection, priorities, switching, actions) | Done                                                |
| Phase 7: hunting state machine (8 states, validated transitions, pause/resume, error recovery) | Done (issues commands; nothing executes them yet) |
| Automation (keyboard/mouse), Start/Pause/Resume/Stop buttons                    | **Not implemented** (Phase 8)                        |

The dashboard shows the hunting state, kills and runtime. The control buttons stay disabled until Phase 8, where the
specification integrates them with the Automation Engine.

### Decision rules

The dashboard's **Current target** row shows what the rules recommend (e.g. `Goblin #2 · 7.2 tiles · Approach (advisory)`);
hover over it for the reason and how every candidate scored or why it was rejected. Nothing is executed yet.
Tune the rules under `Decision` in `appsettings.json`, for example:

```json
"Decision": {
  "TargetPriorities": { "Orc": 2, "Skeleton": 1 },
  "IgnoredTargets": [ "Guard" ],
  "AttackRange": 1,
  "HealHpRatio": 0.5
}
```

Try it without the game: set `GameState:DataSource` to `Simulation`.

### Visual detection (optional, supplementary)

Crop monster sprites from screenshots into PNG files (e.g. `templates/orc.png`, next to the executable), then:

```json
"Detection": { "Templates": [ { "Label": "Orc", "Path": "templates/orc.png", "Threshold": 0.85 } ] }
```

Use the monster's in-game name as the label so tracking can match detections with memory monsters. Calibrate
`Detection:Projection` (tile size, player screen point) by comparing a detection with that monster's memory position.

### From memory fields to game state

Name your memory fields after the game-state convention, and they flow into the player state automatically:
`Player.Hp`, `Player.MaxHp`, `Player.Mp`, `Player.MaxMp`, `Player.Level`, `Player.Name`, `Player.X`, `Player.Y`,
`Player.MapId`. The dashboard's **Game state** row turns **Ready** once HP, MaxHp and position are valid; hover over it
to see validation issues.

### Memory inspection and MemoryLab

- Study guide and workflow: [docs/memory-inspection-guide.md](docs/memory-inspection-guide.md)
- Analysis console: `dotnet run --project tools/LineageClassicHunter.MemoryLab -- <pid|name>`, then `help`
- Configure discovered fields in `appsettings.json` under `MemoryInspection:Fields`

### Pointing the app at the game

Set the game's executable name (with or without `.exe`) in `appsettings.json`:

```json
"WindowsIntegration": { "GameProcessNames": [ "<game executable name>" ] }
```

Until a name is set, the dashboard shows **Game process: Not configured**.

## Requirements

- Windows 10/11 x64
- .NET SDK 10.0.404 or a later 10.0.4xx feature band (see `global.json`)

## Build, test, run

```powershell
dotnet build LineageClassicHunter.slnx
dotnet test --solution LineageClassicHunter.slnx
dotnet run --project src/LineageClassicHunter.App
```

## Configuration

`src/LineageClassicHunter.App/appsettings.json`:

| Key                                                | Default                    | Meaning                                                  |
| -------------------------------------------------- | -------------------------- | -------------------------------------------------------- |
| `Application:Title`                              | `Lineage Classic Hunter` | Window title                                             |
| `Application:ShutdownTimeoutSeconds`             | `10`                     | Graceful shutdown limit (1–120)                         |
| `WindowsIntegration:GameProcessNames`            | `[]`                     | Game process name(s); empty means "Not configured"       |
| `WindowsIntegration:WindowClassName`             | empty                      | Optional exact window class filter                       |
| `WindowsIntegration:WindowTitleContains`         | empty                      | Optional title substring filter                          |
| `WindowsIntegration:PollingIntervalMilliseconds` | `1000`                   | Process/window refresh interval (100–60000)             |
| `MemoryInspection:Enabled`                       | `true`                   | Live memory inspection on/off                            |
| `MemoryInspection:PollingIntervalMilliseconds`   | `250`                    | Field read interval (50–10000)                          |
| `MemoryInspection:OpenRetryIntervalSeconds`      | `5`                      | Wait before retrying a refused attach                    |
| `MemoryInspection:Fields`                        | `[]`                     | `{ Name, Path, Type, Length?, Min?, Max? }` per field  |
| `GameState:DataSource`                           | `Live`                   | `Live` (game) or `Simulation` (mock world)             |
| `GameState:PollingIntervalMilliseconds`          | `200`                    | State rebuild interval (50–10000)                      |
| `GameState:SimulatedMonsterCount` / `SimulationSeed` | `5` / `1`            | Simulation only                                        |
| `MemoryInspection:Collections`                   | `[]`                     | Tables of structures (see the memory guide, step 7)    |
| `Detection:Enabled` / `PollingIntervalMilliseconds` | `true` / `300`        | Visual detection on/off and interval                   |
| `Detection:RequireForegroundWindow`              | `true`                   | Capture only while the game is in front                |
| `Detection:Templates`                            | `[]`                     | `{ Label, Path, Threshold }` per monster sprite        |
| `Detection:Projection`                           | Isometric 64×32          | Screen→world mapping (`Mode`, `TileWidth`, `TileHeight`, `PlayerScreenX/Y`, `FootRatio`) |
| `Tracking:GateDistance` / `MaxMissedFrames`      | `2.0` / `3`              | Association distance / visual track lifetime           |
| `Tracking:VelocitySmoothing`                     | `0.5`                    | Velocity smoothing factor (0–1]                        |
| `Tracking:RequireLabelMatch` / `IncludeVisualOnlyTracks` | `true` / `true`  | Association rules                                      |
| `Decision:DistanceMetric`                        | `Chebyshev`              | `Chebyshev`, `Euclidean` or `Manhattan`                |
| `Decision:AttackRange` / `MaxTargetDistance` / `LeashDistance` | `1` / `12` / `16` | Attack range, acquisition range, keep-target range |
| `Decision:TargetPriorities` / `AllowedTargets` / `IgnoredTargets` | `{}` / `[]` / `[]` | Priority by monster name; name filters |
| `Decision:PriorityWeight` / `LowHpWeight` / `DistanceWeight` | `10` / `5` / `1` | Score weights                                    |
| `Decision:SwitchMargin`                          | `5`                      | Score lead needed to switch targets                    |
| `Decision:StuckTimeoutSeconds` / `IgnoreStuckTargetSeconds` | `8` / `30`    | Abandon a target without progress; ignore it for a while |
| `Decision:MaxTrackAgeSeconds` / `AllowVisualOnlyTargets` / `MinVisualConfidence` | `2` / `true` / `0.85` | Candidate validation |
| `Decision:HealHpRatio` / `HealingCooldownSeconds` | `0.5` / `3`             | Healing rule                                           |
| `Decision:RestHpRatio` / `RestMpRatio` / `RestUntilHpRatio` | `0.6` / `0.2` / `0.9` | Resting rule                                 |
| `Hunting:TickIntervalMilliseconds`               | `200`                    | Decision step interval while hunting (50–5000)         |
| `Hunting:GameUnavailableGraceSeconds`            | `5`                      | Tolerated game-state outage before Error               |
| `Hunting:AutoRecover` / `ErrorRetryIntervalSeconds` / `MaxRecoveryAttempts` | `true` / `5` / `3` | Automatic recovery from Error |
| `Hunting:PostKillRecoverySeconds`                | `1`                      | Recovery pause after a kill                            |
| `ApplicationLogging:MinimumLevel`                | `Information`            | File/debug log level                                     |
| `ApplicationLogging:ActivityFeedMinimumLevel`    | `Information`            | Dashboard activity log level                             |
| `ApplicationLogging:ActivityFeedCapacity`        | `200`                    | Dashboard entries kept                                   |
| `ApplicationLogging:LogDirectory`                | empty                      | Empty means `%LOCALAPPDATA%\LineageClassicHunter\logs` |
| `ApplicationLogging:RetainedFileCountLimit`      | `14`                     | Daily log files kept                                     |
| `ApplicationLogging:FileSizeLimitBytes`          | `10485760`               | Roll size per file                                       |

Invalid settings stop startup with a clear error message.

## Technical boundaries

This project uses only documented Windows APIs with the permissions the operating system grants.
It does not bypass, disable or evade anti-cheat or protected-process mechanisms. If a later phase
finds that the game client blocks an access path (process memory reads, input, screen capture),
that is reported as a limitation, and a transparent alternative is proposed instead.
