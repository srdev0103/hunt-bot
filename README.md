# Lineage Classic Hunter

A modular Windows desktop application (C# / .NET 10 / WPF) for Lineage Classic hunting automation.
Requirements: [MASTER_DEVELOPMENT_SPECIFICATION.md](MASTER_DEVELOPMENT_SPECIFICATION.md).
Architecture and rules: [docs/architecture.md](docs/architecture.md).

## Current status

All 10 spec phases and the audit's corrections C1-C10 are implemented. Every module of the specification has a real
implementation (no placeholders) and is wired into the application.

| # | Module (spec 4) | Status | Notes |
|---|---|---|---|
| 1 | Core Application | Complete | Lifecycle, configuration, DI, module registration, settings |
| 2 | Windows Integration | Complete | Process identification (configuration-driven), window tracking, runtime game-instance selection |
| 3 | Memory Inspection | Complete | Read-only sessions, pointer paths, validation, collections; analytics in `memlab.exe`. The memory **layout is yours to configure** |
| 4 | Game State Provider | Complete | Process, memory, screen-analysis and simulation providers; pair merge; validation; visual verification |
| 5 | Detection Engine | Complete | OpenCV template matching and projection; screen analysis (HP/MP bars, death indicator). Needs your templates/regions |
| 6 | Monster Tracking | Complete | Identity, position, velocity; memory + visual fusion; time-based ageing |
| 7 | Decision Engine | Complete | Rule-based selection, priorities, distance, switching (baseline progress, unknown-HP limit), actions |
| 8 | Hunting Engine | Complete | 8-state machine, validated transitions, pause/resume, recovery; confirmed/probable kills, lost and abandoned targets |
| 9 | Automation Engine | Complete | Documented SendInput mouse/keyboard, foreground-only, cancellation, ordered commands |
| 10 | Logging & Monitoring | Complete | Activity, errors, statistics, runtime status, performance, diagnostics |
| 11 | UI Dashboard | Complete | Dashboard, controls, status indicators, activity log, Settings, Diagnostics window, dark/light theme |

### What has been verified, and what has not

| Level | Status |
|---|---|
| **Build** | Verified: the whole solution builds with 0 warnings (warnings are errors) |
| **Unit tests** | Verified: every module, with fakes of its collaborators |
| **Integration tests** | Verified: the real container end to end, with the game exposed as process memory (read through the real Windows Integration and Memory Inspection), as synthetic screen frames (found by the real Detection and Screen Analysis), and as a direct provider; plus real-OS tests against the test's own process |
| **Runtime behaviour** | Partly: the application starts and stops cleanly; the UI is covered by XAML smoke tests |
| **Against the real game** | **Not verified.** Process name, memory layout, detection templates, screen regions, projection and keys must be configured and calibrated on the real client; whether the game accepts SendInput is untested. The shipped configuration identifies no game and therefore does nothing until configured |

### Logging & Monitoring (Module 10)

Module 10 observes the other modules through their public events; the modules do not call it.

- **Activity Logger** (`IActivityLogger`): typed hunting activity (session started/paused/resumed/stopped, target
  engaged/switched/abandoned/lost, confirmed and probable kills, healing and rest key presses, hunting errors and
  automatic recoveries, blocked input, game data connected/disconnected). Each record is also a log line (source
  *Activity*), so it appears in the log file and the dashboard's activity log. The modules' own transition lines are
  Debug, so each event is shown once.
- **Error Logger** (`IErrorLog`): every warning and error from any component, counted per level and source, with the
  most recent entries (exception type and message kept separately).
- **Hunting Statistics** (`IHuntingStatisticsMonitor`): per session, the Hunting Engine's own counts (confirmed,
  probable, lost, abandoned, engaged) and active time, plus derived values: kills per hour (confirmed and estimated),
  average time to kill, paused time, healing and rest presses, errors per cause, automatic recoveries, and a history of
  ended sessions.
- **Runtime Status Monitoring** (`IRuntimeStatusMonitor`): one health level (inactive / good / warning / error) and a
  short summary per module, updated on every module change. The same rules (`HealthRules`) colour the dashboard's dots.
- **Performance Monitoring** (`IPerformanceMonitor`): every few seconds, each module's timings (runs, failures, last /
  average / maximum duration, overruns where a poll took longer than its interval) plus module-specific values, and the
  process's CPU, memory, threads, handles and garbage collections. A worker that keeps overrunning produces a warning.
- **Diagnostic Information** (`IDiagnosticsProvider`): a plain-text report of the application, environment, game
  connection, a configuration summary (names and counts, never memory offsets), module health, performance, errors,
  statistics, recent activity and hints for common problems (for example input blocked by an elevated game). Paths under
  your profile are shortened to `%LOCALAPPDATA%` / `%USERPROFILE%`.
- **Diagnostics window** (header button): module health, the performance table, warnings and errors (with Clear),
  hunting statistics and ended sessions, and **Copy report** / **Save report…**. It is a separate window, so the
  dashboard stays compact and usable while it is open.

### Integration tests

`LineageClassicHunter.IntegrationTests` builds the real application (composition root, every module, shipped
`appsettings.json`) and replaces only its edges: the game window, the game (a small scripted world that reacts to the
application's clicks and keys) and Windows' input queue (no real input is ever sent). It covers complete hunts from
game data to clicks and back, healing, pause/resume, losing focus, game outages and recovery, player death, blocked
input, failing providers and observers, a module failing at startup, shutdown during a hunt, the dashboard showing the
real services, repeated sessions without thread or handle leaks, and performance budgets.

The **boundary tests** go further: the scripted world is exposed the way the real game is. As **process memory** (a
native block in the test process, laid out like game data behind pointers), it is found by the real Windows Integration
and read by the real Memory Inspection with `ReadProcessMemory`; as **screen pixels** (synthetic frames with monster
sprites), it is found by the real Detection Engine (OpenCV template matching) and fused by Tracking. Every module of
the spec's data flow then takes part, including broken pointers, denied memory access, failing capture and the
`Simulation` data source. Only the test process's own memory is ever read. Measured on a desktop: the
whole decision chain takes about 0.3 ms per step with 200 monsters (budget 20 ms; a hunting step is 200 ms).

### Dashboard

- **Header:** application status, theme toggle (moon/sun), Diagnostics, Settings (gear).
- **Hunting card:** hunting state, current target, kills, runtime (with confirmed kills per hour after a minute of
  active hunting), automation. *Kills* shows **confirmed** kills
  (seen dead while attacked); next to it, when non-zero: "+3 probable (≈15 estimated) · 2 lost · 4 abandoned". Probable
  kills (vanished while attacked, not confirmed) are never added to the confirmed count; *abandoned* targets were left
  while still alive (stuck, beyond the leash, or switched away from). Coloured dots: green = working,
  amber = needs attention or paused, red = failed or blocked, grey = off/idle.
- **Game connection:** one dot per stage (process → window → memory → game state → screen analysis) so you can see where a problem is.
- **Game instance selector** (inside *Game connection*, only when several game processes are running): pick the
  instance by PID, start time and window title, then **Select**; **Clear** forgets the choice. Locked while a hunt is
  running or paused. The Settings panel's window picker is different: it sets *how* the game is identified
  (process name, title/class filters) and applies after a restart.
- **Recent activity:** warnings in amber, errors in red; **Clear** empties the list (log files are kept).

### Settings panel and theme

Open **Settings** (gear) to pick the game window from a list of running applications (this fills in the process name),
and to edit the common settings: data source, targeting and healing thresholds, keys, click timing and the screen
projection. Values are checked with the same rules as at startup before they are saved; mistakes are listed in red.

- Saved settings go to `%LOCALAPPDATA%\LineageClassicHunter\usersettings.json` and override `appsettings.json`.
  Only values that differ from `appsettings.json` are stored; delete the file (or use **Reset to defaults** and Save)
  to go back to the defaults.
- Settings apply when the application is restarted. The theme applies at once.
- Theme: **System** follows Windows' light/dark app mode; the toggle in the header switches between Light and Dark.
- Memory fields and collections and detection templates are still edited in `appsettings.json`.

### Hunting controls

1. Configure the game (`WindowsIntegration:GameProcessNames`), memory fields/collections, and, if wanted, the heal and
   rest keys (`Automation:Keys`).
2. Press **Start**, then **click into the game window**. Input is only sent while the game window is in the foreground;
   clicking any other window (including this dashboard) stops input at once. The **Automation** row shows what is happening.
3. **Pause** halts input and keeps the hunt's state; **Resume** continues; **Stop** ends the session.

Control scheme: monsters are attacked by left-clicking them; movement (approach, search patrol) is by left-clicking the
ground. If the game runs as administrator, run this application as administrator too, or Windows will block the input
(shown as "Input blocked").

### Decision rules

The dashboard's **Current target** row shows what the rules recommend (e.g. `Goblin #2 · 7.2 tiles · Approach (advisory)`);
hover over it for the reason and how every candidate scored or why it was rejected. While a hunt runs, the row shows the
hunt's real target instead.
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

### Screen calibration window

The toolbar's **Screen calibration** button (crop icon) opens a window that does the screen setup for you:

1. **Capture game window**: the window hides, counts down (default 3 s; bring the game to the front), captures the
   visible game window and comes back. Only what is on screen is captured; nothing is read from the game process.
2. Drag a rectangle over the capture (shown 1:1, so the rectangle is in the game's client-area pixels).
3. **Save as monster template**: enter the monster's name; the crop is saved as a PNG next to your settings
   (`%LOCALAPPDATA%\LineageClassicHunter\templates`) and added to `Detection:Templates`. Select the monster tightly;
   capture a few poses for reliable detection.
4. **Use as HP bar** / **Use as MP bar**: select only the bar, while it is full. Its region is saved, and its colour
   range is estimated with the same HSV conversion the screen analysis uses (a red bar gets a range that wraps around
   hue 0). Doing it again replaces the earlier bar.

Everything is validated and saved to your `usersettings.json`; restart the application to apply it (the dashboard keeps
a notice until you do).

### Screen-only play (when memory cannot be read)

If the game's memory cannot be read (the dashboard shows **Memory: Access denied**, e.g. a protected client), nothing
tells the application where the player is, and the hunt stops with *Player position is unknown*. Turn on **Settings →
Screen-only position** (`GameState:PlayerRelativeWhenPositionUnknown`) and turn **Memory inspection** off, then restart:

- The player is assumed at the screen anchor (`ScreenProjection:PlayerScreenX/Y`, default the centre of the game view),
  and monsters found on screen are measured from there; the game-state row shows *screen-only position*.
- This needs monster templates (detection) and, for healing and resting, the HP/MP bars (screen analysis): use the
  calibration window. `ScreenProjection` (tile size) must match the game for distances and clicks to be right.
- Limitation: these coordinates move with the player. While the character walks, every monster appears to shift; a
  monster that shifts more than `Tracking:GateDistance` (2 tiles) between two detection frames gets a new identity, which
  the statistics count as a lost target. A real position from memory always takes precedence.

### Visual detection (optional, supplementary)

Use the calibration window above, or crop monster sprites from screenshots into PNG files (e.g. `templates/orc.png`,
next to the executable) yourself, then:

```json
"Detection": { "Templates": [ { "Label": "Orc", "Path": "templates/orc.png", "Threshold": 0.85 } ] }
```

Use the monster's in-game name as the label so tracking can match detections with memory monsters. Calibrate
`ScreenProjection` (tile size, player screen point) by comparing a detection with that monster's memory position. The same projection aims Automation's clicks, so calibrate it before hunting.

### Screen analysis (optional, supplementary)

The player's HP/MP bars and a death indicator can be read from the screen and fed into the game state, for example when
memory supplies no HP, or as a cross-check. Measure the bar's rectangle in the game's client area (pixels) and its
colour in HSV (OpenCV ranges: hue 0–179, saturation/value 0–255; a hue range like 170–10 wraps around red):

```json
"ScreenAnalysis": {
  "Bars": [ { "Field": "Player.Hp", "Region": { "X": 20, "Y": 20, "Width": 200, "Height": 12 },
              "Direction": "LeftToRight", "HueMin": 170, "HueMax": 10, "SaturationMin": 120, "ValueMin": 120 } ],
  "Indicators": [ { "Name": "Player.Dead", "Template": "templates/dead.png", "Threshold": 0.85 } ]
}
```

**Visual verification.** When both memory and the screen supply HP (or MP), they are compared on every refresh:
agreement within `GameState:VisualVerification:RatioTolerance` (10 %) is *verified*; a disagreement that lasts
`ConsecutiveMismatches` refreshes (5) is a *mismatch*: a warning in the game state, an amber game-state dot, an activity
entry and a diagnostics hint. Memory still wins the merge; the mismatch tells you a memory offset has probably changed
(for example after a game update). The comparison uses each source's own values, never the merged ones.

Bars become percentages (HP 73 of 100). HP and MaxHp are always taken together from one source, and memory wins when
it supplies a complete pair, so a percentage is never mixed with memory values. The dashboard shows screen HP as
"HP 73 % (screen)" and the reading in its *Screen analysis* row. Like detection, it only reads while the game window is
in the foreground.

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

Open **Settings**, choose the game in **Select game window** (or type its executable name, with or without `.exe`),
Save and restart. This is saved to your own `%LOCALAPPDATA%\LineageClassicHunter\usersettings.json`, which overrides
the shipped defaults:

```json
"WindowsIntegration": { "GameProcessNames": [ "<game executable name>" ] }
```

Do not put the game in the shipped `appsettings.json`: it must identify no game (a test enforces this), otherwise the
tests built from it would find and inspect whatever game is running on the machine. Until a name is set, the dashboard
shows **Game process: Not configured**.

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

`src/LineageClassicHunter.App/appsettings.json` (values saved by the Settings panel override these):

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
| `GameState:PlayerRelativeWhenPositionUnknown`    | `false`                  | Screen-only play: assume the player at the screen anchor when no source supplies a position (Settings: *Screen-only position*) |
| `MemoryInspection:Collections`                   | `[]`                     | Tables of structures (see the memory guide, step 7)    |
| `Detection:Enabled` / `PollingIntervalMilliseconds` | `true` / `300`        | Visual detection on/off and interval                   |
| `Detection:RequireForegroundWindow`              | `true`                   | Capture only while the game is in front                |
| `Detection:Templates`                            | `[]`                     | `{ Label, Path, Threshold }` per monster sprite        |
| `Tracking:MaxVisualTrackAgeSeconds` / `AgeingIntervalMilliseconds` | `3` / `500` | Drop visual-only tracks not confirmed for this long (also when detection stops); how often ages are checked |
| `ScreenAnalysis:Enabled` / `PollingIntervalMilliseconds` / `RequireForegroundWindow` | `true` / `250` / `true` | Screen analysis on/off, interval, foreground-only |
| `ScreenAnalysis:Bars`                            | `[]`                     | `{ Field (Player.Hp/Player.Mp), Region, Direction, HueMin/Max, SaturationMin/Max, ValueMin/Max, MinLineCoverage }` |
| `ScreenAnalysis:Indicators`                      | `[]`                     | `{ Name (Player.Dead), Template, Region, Threshold }`  |
| `GameState:VisualVerification:RatioTolerance` / `ConsecutiveMismatches` | `0.10` / `5` | Memory vs screen: allowed HP/MP ratio difference; refreshes of disagreement before a mismatch |
| `ScreenProjection`                               | Isometric 64×32          | Shared screen↔world mapping for Detection and Automation (`Mode`, `TileWidth`, `TileHeight`, `PlayerScreenX/Y`, `FootRatio`) |
| `Tracking:GateDistance` / `MaxMissedFrames`      | `2.0` / `3`              | Association distance / visual track lifetime           |
| `Tracking:VelocitySmoothing`                     | `0.5`                    | Velocity smoothing factor (0–1]                        |
| `Tracking:RequireLabelMatch` / `IncludeVisualOnlyTracks` | `true` / `true`  | Association rules                                      |
| `Decision:DistanceMetric`                        | `Chebyshev`              | `Chebyshev`, `Euclidean` or `Manhattan`                |
| `Decision:AttackRange` / `MaxTargetDistance` / `LeashDistance` | `1` / `12` / `16` | Attack range, acquisition range, keep-target range |
| `Decision:TargetPriorities` / `AllowedTargets` / `IgnoredTargets` | `{}` / `[]` / `[]` | Priority by monster name; name filters |
| `Decision:PriorityWeight` / `LowHpWeight` / `DistanceWeight` | `10` / `5` / `1` | Score weights                                    |
| `Decision:SwitchMargin`                          | `5`                      | Score lead needed to switch targets                    |
| `Decision:StuckTimeoutSeconds` / `IgnoreStuckTargetSeconds` | `8` / `30`    | Abandon a target without progress (HP falling or distance shrinking, measured against the last progress); ignore it for a while |
| `Decision:UnknownHpAttackTimeoutSeconds`         | `60`                     | Limit for attacking a target in range whose HP cannot be read (no damage evidence); `0` = no limit. Also in the Settings panel |
| `Decision:ProgressDistance`                      | `0.5`                    | Distance decrease that counts as approach progress     |
| `Decision:ProgressHpRatio`                       | `0.02`                   | HP decrease that counts as damage (progress); smaller changes are treated as HP-bar noise |
| `Decision:NetProgressTimeoutSeconds`             | `24`                     | Abandon a target in range whose HP has not fallen overall for this long (it regenerates as fast as it is hit); `0` = off |
| `Decision:MaxTrackAgeSeconds` / `AllowVisualOnlyTargets` / `MinVisualConfidence` | `2` / `true` / `0.85` | Candidate validation |
| `Decision:HealHpRatio` / `HealingCooldownSeconds` | `0.5` / `3`             | Healing rule                                           |
| `Decision:RestHpRatio` / `RestMpRatio` / `RestUntilHpRatio` | `0.6` / `0.2` / `0.9` | Resting rule                                 |
| `Hunting:TickIntervalMilliseconds`               | `200`                    | Decision step interval while hunting (50–5000)         |
| `Hunting:GameUnavailableGraceSeconds`            | `5`                      | Tolerated game-state outage before Error               |
| `Hunting:AutoRecover` / `ErrorRetryIntervalSeconds` / `MaxRecoveryAttempts` | `true` / `5` / `3` | Automatic recovery from Error |
| `Hunting:PostKillRecoverySeconds`                | `1`                      | Recovery pause after a (confirmed or probable) kill    |
| `Hunting:VanishedKillMaxHpRatio`                 | `0.5`                    | A target that vanishes while attacked is a *probable* kill only if its last known HP is at most this (or unknown); otherwise it is *lost* |
| `Automation:Enabled`                             | `true`                   | When false, no input is ever sent                      |
| `Automation:Keys:Heal` / `Keys:Rest`             | empty                    | Key names (`F5`, `Q`, `1`, `Space`, `NumPad1`, …); empty = skipped |
| `Automation:AttackRepeatMilliseconds` / `MoveRepeatMilliseconds` / `HealRepeatMilliseconds` | `1000` / `600` / `3000` | Re-click / re-press intervals |
| `Automation:MinInputIntervalMilliseconds`        | `120`                    | Minimum gap between inputs                             |
| `Automation:ClickHoldMilliseconds` / `KeyHoldMilliseconds` | `40` / `40`    | How long buttons/keys are held                         |
| `Automation:TargetClickOffsetY`                  | `20`                     | Click this many pixels above a monster's feet          |
| `Automation:ClientMarginPixels`                  | `30`                     | Keep clicks this far inside the window edges           |
| `Automation:ApproachStopShortTiles`              | `1`                      | Move-click this far short of the target                |
| `Automation:SearchRadiusTiles` / `SearchWaypointToleranceTiles` / `SearchWaypointTimeoutSeconds` | `8` / `1.5` / `8` | Search patrol |
| `Automation:FaultBackoffSeconds`                 | `2`                      | Wait after blocked input                               |
| `Ui:Theme`                                       | `System`                 | `System`, `Light` or `Dark`                              |
| `ApplicationLogging:MinimumLevel`                | `Information`            | File/debug log level                                     |
| `ApplicationLogging:ActivityFeedMinimumLevel`    | `Information`            | Dashboard activity log level                             |
| `ApplicationLogging:ActivityFeedCapacity`        | `200`                    | Dashboard entries kept                                   |
| `ApplicationLogging:ErrorLogCapacity`            | `100`                    | Recent warnings/errors kept by the error log (counts are unbounded) |
| `Monitoring:ActivityCapacity`                    | `500`                    | Activity records kept in memory (all are also logged)    |
| `Monitoring:SessionHistoryCapacity`              | `20`                     | Ended hunting sessions kept in the statistics history    |
| `Monitoring:SampleIntervalSeconds`               | `5`                      | Performance sampling interval                            |
| `Monitoring:OverrunWarningSamples`               | `3`                      | Consecutive samples with overruns before a performance warning |
| `ApplicationLogging:LogDirectory`                | empty                      | Empty means `%LOCALAPPDATA%\LineageClassicHunter\logs` |
| `ApplicationLogging:RetainedFileCountLimit`      | `14`                     | Daily log files kept                                     |
| `ApplicationLogging:FileSizeLimitBytes`          | `10485760`               | Roll size per file                                       |

Invalid settings stop startup with a clear error message.

## Technical boundaries

This project uses only documented Windows APIs with the permissions the operating system grants.
It does not bypass, disable or evade anti-cheat or protected-process mechanisms. If a later phase
finds that the game client blocks an access path (process memory reads, input, screen capture),
that is reported as a limitation, and a transparent alternative is proposed instead.
