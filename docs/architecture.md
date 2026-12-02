# Architecture

This document describes the solution structure, the rules every change must follow, and how each module works as
implemented (phases 1-10 and the audit's corrections C1-C10).
The authoritative requirements are in [MASTER_DEVELOPMENT_SPECIFICATION.md](../MASTER_DEVELOPMENT_SPECIFICATION.md).

## Solution layout

```
LineageClassicHunter.slnx
src/
  LineageClassicHunter.Abstractions            Contracts only: interfaces, enums, data models (no dependencies)
  LineageClassicHunter.Core                    Module 1: ApplicationManager, lifecycle, settings, module registration
  LineageClassicHunter.Infrastructure.Logging  Serilog pipeline, in-memory activity feed and error log (Module 10)
  LineageClassicHunter.WindowsIntegration      Module 2: process monitor, window tracker, Win32 interop (Phase 2)
  LineageClassicHunter.MemoryInspection        Module 3: read-only memory sessions, field reader, scanner (Phase 3)
  LineageClassicHunter.GameStateProvider       Module 4: data providers, merge, validation, centralized state (Phase 4)
  LineageClassicHunter.Detection               Module 5: GDI capture, OpenCV template matching, projection; screen analysis (C7)
  LineageClassicHunter.Tracking                Module 6: identity/position/velocity tracking, memory + visual fusion (Phase 5)
  LineageClassicHunter.Decision                Module 7: rule-based target selection and action determination (Phase 6)
  LineageClassicHunter.Hunting                 Module 8: hunting state machine, lifecycle, coordination, error recovery (Phase 7)
  LineageClassicHunter.Automation              Module 9: SendInput keyboard/mouse, command execution, session controls (Phase 8)
  LineageClassicHunter.Monitoring              Module 10: activity, statistics, runtime status, performance, diagnostics (C5-C6)
  LineageClassicHunter.Infrastructure.Hosting  Shared module utilities: PollingWorker, OperationRecorder (references no solution project)
  LineageClassicHunter.App                     WPF UI (Module 11) and the composition root
tools/
  LineageClassicHunter.MemoryLab               memlab.exe: interactive memory-analysis console (uses Module 3's public API)
tests/
  LineageClassicHunter.Core.Tests
  LineageClassicHunter.Infrastructure.Logging.Tests
  LineageClassicHunter.WindowsIntegration.Tests Unit tests (fake native layer) + real-OS integration tests
  LineageClassicHunter.MemoryInspection.Tests  Simulated address space + real-process memory tests
  LineageClassicHunter.GameStateProvider.Tests Providers, merge/validation rules, manager, simulation, registration
  LineageClassicHunter.Detection.Tests         Synthetic scenes (OpenCV-drawn sprites), projection, real GDI capture
  LineageClassicHunter.Tracking.Tests          Association, fusion, ageing, velocity, event-driven updates
  LineageClassicHunter.Decision.Tests          Every rule, scoring, switching/stuck scenarios, full hunt sequence, advisor
  LineageClassicHunter.Infrastructure.Hosting.Tests  PollingWorker lifecycle, error isolation, idempotent stop
  LineageClassicHunter.Hunting.Tests           All 64 state pairs, lifecycle commands, coordination, kills, error recovery
  LineageClassicHunter.Automation.Tests        Click geometry, raw SendInput events, cancellation/release, safety guards
  LineageClassicHunter.Monitoring.Tests        Activity records from module events, statistics derivation, logging, registration
  LineageClassicHunter.App.Tests               View models, settings storage/validation, themes, composition, XAML smoke tests
  LineageClassicHunter.IntegrationTests        Full system: real container + scripted world; pipeline, errors, lifecycle, resources, performance
  LineageClassicHunter.Architecture.Tests      Dependency rules and module-contract guards
```

## Dependency rules

```
     Abstractions               Infrastructure.Hosting      (both reference no solution project)
      ▲     ▲      ▲                  ▲
      │     │      │                  │
    Core  Logging  <Module> ──────────┘                    (modules: Abstractions + Hosting only; never each other)
      ▲     ▲      ▲
      └─────┴──────┘
           App                 (composition root: the only project that references implementations)
```

1. `Abstractions` references only the .NET base class library.
2. `Infrastructure.Hosting` (shared module utilities such as `PollingWorker`) references no solution project.
3. Module projects reference `Abstractions` and, optionally, `Infrastructure.Hosting`; never another module or the UI.
4. Modules communicate only through interfaces in `Abstractions`.
5. Only `App` references WPF and concrete implementations.
6. These rules are enforced by `LineageClassicHunter.Architecture.Tests`.

## Module map

| # | Module | Contract namespace (Abstractions) | Status |
|---|--------|-----------------------------------|----------------------|
| 1 | Core Application | `Application` | **Implemented** (`IApplicationManager`, `IApplicationModule`) |
| 2 | Windows Integration | `WindowsIntegration`, `Geometry` | **Implemented** (`IProcessMonitor`, `IWindowTracker`, `IWindowCandidateProvider`) |
| 3 | Memory Inspection | `MemoryInspection` | **Implemented** (`IMemoryInspector`, `IProcessMemoryProvider`, `IMemoryDataReader`, `IMemoryScanner`); see [memory-inspection-guide.md](memory-inspection-guide.md) |
| 4 | Game State Provider | `GameState` | **Implemented** (`IGameStateProvider`; provider contracts `IProcessDataProvider`, `IMemoryDataProvider`, `IScreenAnalysisDataProvider`; pair merge, `ValueSources`, visual `Verification`) |
| 5 | Detection Engine | `Detection` | **Implemented** (`IMonsterDetector`; the screen analysis implements `IScreenAnalysisDataProvider`) |
| 6 | Monster Tracking | `Tracking` | **Implemented** (`IMonsterTracker`) |
| 7 | Decision Engine | `Decision` | **Implemented** (`ITargetSelector`, `IDecisionEngine`, advisory `IDecisionAdvisor`) |
| 8 | Hunting Engine | `Hunting` | **Implemented** (`IHuntingEngine`, the 8 spec states, sequenced `HuntingCommand`s executed by Automation) |
| 9 | Automation Engine | `Automation` | **Implemented** (`IInputController`, `IAutomationEngine`, `IHuntingSessionController`) |
| 10 | Logging & Monitoring | `Monitoring` | **Implemented (C5, C6)**: Serilog, `IActivityFeed`, `IErrorLog`, `IActivityLogger`, `IHuntingStatisticsMonitor`, `IRuntimeStatusMonitor` (`HealthRules`), `IPerformanceMonitor` (`IPerformanceSource`), `IDiagnosticsProvider` |
| 11 | UI Dashboard | (App project) | **Implemented** (dashboard, status indicators, controls, activity log, Settings panel, dark/light theme) |

In Phase 1 the module interfaces were *provisional* (name, namespace and responsibility reserved, no members) and each
was finalized in its own phase as a reported contract change. None is provisional any more: the last one,
`IActivityLogger`, was finalized by correction C5 (D59).

## Adding a module

1. Define or finalize the module's interfaces and data contracts in `Abstractions/<Module>/`.
2. Create `src/LineageClassicHunter.<Module>` referencing `Abstractions` (and, if needed, `Infrastructure.Hosting`).
3. Provide `services.Add<Module>()` in that project. If the module needs startup/shutdown work,
   implement `IApplicationModule` and register it with `services.AddApplicationModule<T>()`.
4. Create `tests/LineageClassicHunter.<Module>.Tests` with mocks for any dependencies.
5. Call `services.Add<Module>()` in `App/Composition/CompositionRoot.cs` in integration order.
6. Add the project to `DependencyRuleTests` (module rules) and, for a spec interface, to
   `ModuleContractTests.ImplementedInterfaces`; update the module map above.
7. If it has a worker or measurable work, implement `IPerformanceSource` on its lifecycle class and register it (D60).

## Windows Integration (Module 2)

| Component | Responsibility |
|-----------|----------------|
| `ProcessMonitor` (`IProcessMonitor`) | Finds processes by the configured names. Identifies a process by ID **and** start time, which guards against ID reuse. Auto-selects a single match; with several matches it reports `SelectionRequired` until `SelectProcess(pid)` is called. |
| `WindowTracker` (`IWindowTracker`) | Finds the selected process's main window: visible, unowned, not a tool window, matching the optional class and title filters, largest first, and kept stable once chosen. Reports bounds, client area, DPI, state, foreground and responsiveness. |
| `WindowsIntegrationModule` (`IApplicationModule`, order 200) | Polls on a background task at `PollingIntervalMilliseconds`: process first, then window. Starts and stops with the application. |
| `NativeProcessApi` / `NativeWindowApi` | Source-generated P/Invoke (`LibraryImport`) wrappers behind internal interfaces, so the logic is unit-tested with fakes. |

**Access boundary.** Processes are opened with `PROCESS_QUERY_LIMITED_INFORMATION` only. That right cannot read
or write memory. If the OS denies even this, the process is still reported, with
`IsInformationRestricted = true` and a reason; the denial is never worked around. Window queries are read-only:
nothing here moves, focuses or sends input to the game window.

**Change reporting.** Both services raise `Changed` only when their snapshot actually changes. Subscriber exceptions
are isolated and logged. Status changes are logged at Information; moves and focus changes at Debug.

**Polling vs. hooks.** Polling was chosen over `SetWinEventHook` and process-creation events. It is deterministic, needs
no message-loop thread, and detects every state (start, exit, restart, move, minimize, hang) through one code path.
At the default 1 s interval, the cost is one process enumeration plus a few window queries.

## Game State Provider (Module 4)

```
IProcessMonitor + IWindowTracker ─► ProcessDataProvider  (priority 100) ─┐
IMemoryInspector ─────────────────► MemoryDataProvider   (priority 200) ─┤
ScreenAnalysisDataProvider (C7) ──► IScreenAnalysisDataProvider (50) ───┼─► GameStateManager ─► GameState ─► Changed
SimulatedGameDataProvider (only when DataSource = Simulation) ───────────┘    collect → merge → validate → status
```

- **Pairs** (D62): HP/MaxHp and MP/MaxMp are taken together from the highest-priority provider with a complete,
  plausible pair (max > 0, value ≥ 0); a provider skipped for an incomplete pair is reported as a warning.
  `GameState.ValueSources` records which kind of provider supplied HP, MP and position (cleared when validation
  removes the value), so the UI can show screen percentages as such.
- **Visual verification** (C8, D63): `GameStateManager.Build` is collect → **verify** → merge → validate.
  `VisualStateVerifier` receives the providers' raw contributions (never the merged or validated state), takes per kind
  (Memory, ScreenAnalysis) the highest-priority complete, plausible pair, and compares the HP ratio, MP ratio (within
  `RatioTolerance`) and alive. A disagreement becomes a **Mismatch** only after `ConsecutiveMismatches` refreshes (until
  then the fact keeps its status), adds a Warning issue (`Verification.Player.Hp`, …) and is exposed as
  `GameState.Verification`; it never changes the merged values. Module 10 records entering/leaving a mismatch, the
  health rules show a Ready state with a mismatch as Warning, and the diagnostic report adds a hint.
- **Merge**: for each value, the *available* provider with the highest priority that supplies it wins; lower-priority
  providers fill gaps. Memory outranks screen analysis (the spec makes OpenCV supplementary).
- **Memory mapping by convention**: memory fields named `Player.Hp`, `Player.MaxHp`, `Player.Mp`, `Player.MaxMp`,
  `Player.Level`, `Player.Name`, `Player.X`, `Player.Y`, `Player.MapId` (`GameStateFieldNames`) become player values.
  Other memory fields stay analysis-only. Invalid memory fields are skipped and reported as warnings.
- **Validation**: impossible values (negative HP, non-positive MaxHp or level, non-finite positions, monster HP ratio
  outside 0..1) are *removed* and reported as errors; suspicious ones (HP above MaxHp, duplicate monster IDs) are warnings.
- **Status**: `Unavailable` (no game process / no provider), `Ready` (process + window + HP, MaxHp, position, no errors),
  otherwise `Partial`.
- **Publishing**: a new immutable `GameState` (with an incremented `Sequence`) only when content changes.
  A provider that throws is isolated and reported; the others still contribute.
- **Simulation**: a deterministic world (function of elapsed time and seed) for developing Phases 6–8 without the game.

## Detection and Tracking (Modules 5–6)

```
IWindowTracker ─(client area)─► GdiScreenCapture ─► frame ─► TemplateMatcher ─► matches
IGameStateProvider ─(player position)──────────────────────► ScreenToWorldProjection ─► DetectionSnapshot
                                                                                           │
IGameStateProvider.Monsters (memory: stable IDs) ──► MonsterTracker ◄──────────────────────┘
                                                         └─► TrackingSnapshot (TrackedMonster: id, position, velocity, sources)
```

- **Capture** copies the game's client area from the desktop DC (BitBlt + GetDIBits). That works for DirectX games but sees
  only what is visible, so by default detection runs only while the game window is in the foreground.
- **Template matching**: `TM_CCOEFF_NORMED` per template; peaks above the threshold are taken one at a time with
  their neighbourhood suppressed; non-maximum suppression across templates.
- **Projection**: the box's "feet" point relative to the player's screen point → isometric (or linear) tile offset → world position.
- **Tracking**: game-state monsters are matched by ID (authoritative: removed as soon as the game state drops them).
  Detections are associated greedily by distance within `GateDistance` (deterministic tie-breaking). A detection only
  *confirms* a game-state track; it moves visual-only tracks, which age out after `MaxMissedFrames` frames or, by
  time, after `MaxVisualTrackAgeSeconds` without confirmation (C9).
  Event-driven: the tracker updates whenever the game state or detections change. A light maintenance timer
  (`AgeingIntervalMilliseconds`) runs the same update so tracks also age when no event arrives (detection stopped).

**Why visual detections join at Tracking, not in the Game State Provider:** projection needs the player position
from the game state. Feeding detections back into the game state as an `IScreenAnalysisDataProvider` would create a
dependency cycle. The spec's data flow (Detection → Tracking ← Game State) is followed instead;
Non-circular screen data does go through `IScreenAnalysisDataProvider`: the **Screen Analysis Data Provider** (C7, in
the Detection project, the only one allowed to use OpenCV) reads the HP/MP bars (HSV mask; per column/row coverage; the
fill is the last filled line) and the `Player.Dead` indicator (template matching) from the captured client area. It
depends only on the window tracker and the capture, never on the game state, so there is no cycle. Its own worker
(`ScreenAnalysisModule`, order 350) refreshes it; `Collect` returns the latest reading as percentages (`Hp` 0–100,
`MaxHp` 100). Priority 50: memory wins whenever it supplies a complete pair.

## Decision Engine (Module 7)

`IDecisionEngine.Decide(state, tracking, memory, now)` is **pure**: all history the rules need (engaged target and its
progress, temporarily ignored targets, last healing time, resting flag) travels in `DecisionMemory`, which is passed in
and returned. The same input always gives the same decision.

**Action rules** (first match wins):

| # | Condition | Action |
|---|-----------|--------|
| 1 | Game state unavailable / player position unknown | Wait |
| 2 | Player dead | Wait |
| 3 | HP ≤ `HealHpRatio` and healing cooldown elapsed | UseHealing (even in combat) |
| 4 | Not engaged and (HP < `RestHpRatio` or MP < `RestMpRatio` or resting and HP < `RestUntilHpRatio`) | Rest |
| 5 | Target within `AttackRange` | Attack |
| 6 | Target farther away | Approach |
| 7 | No target | Search |

**Target selection** (`ITargetSelector`):

1. *Validation*: alive, same map, confirmed within `MaxTrackAgeSeconds`, within `MaxTargetDistance` (`LeashDistance`
   for the engaged target), allowed/ignored name lists, not temporarily ignored, visual-only tracks confident enough.
   Every rejection is recorded with its reason.
2. *Score*: `priority × PriorityWeight + (1 − HP) × LowHpWeight − distance × DistanceWeight`; ties are broken by
   distance, then track ID.
3. *Switching*: keep the engaged target unless it becomes invalid, is **stuck** (below; then it is ignored for
   `IgnoreStuckTargetSeconds`), or another candidate beats it by more than `SwitchMargin` (hysteresis).

**Stuck detection** (`TargetLock` baselines, D55, D68):

- *Progress* = HP fell at least `ProgressHpRatio` (0.02) below the **baseline** HP, or the distance shrank to
  baseline − `ProgressDistance` or less. The distance baseline only moves on progress, so slow steady approaches
  accumulate and back-and-forth movement does not count. The HP baseline also **follows regeneration upward** without
  restarting the clock, so a target that healed (e.g. while the player rested) is not abandoned just because it has not
  yet fallen below its earlier lowest HP; smaller changes than `ProgressHpRatio` are treated as HP-bar noise. The first
  time a target's HP becomes known it becomes the HP baseline and restarts the clock (once per lock).
- *Net damage* (in range, HP known): a second clock requires HP to fall `ProgressHpRatio` below the HP at the last net
  damage (`TargetLock.NetHpReference`) within `NetProgressTimeoutSeconds` (24 s; `0` = off). It catches a target that
  regenerates as fast as it is hit, whose individual hits still count as progress. Leaving the attack range clears it.
- Which timeout applies:

| Situation | Clock starts at | Timeout |
|---|---|---|
| Within `AttackRange`, HP known | last progress; and last net damage | `StuckTimeoutSeconds` (8 s); `NetProgressTimeoutSeconds` (24 s), whichever runs out first |
| Within `AttackRange`, HP **unknown** (visual-only track, memory without HP) | last progress | `UnknownHpAttackTimeoutSeconds` (60 s; `0` = none) |
| Out of range (approaching) | later of last progress and `LastInRangeAt` | `StuckTimeoutSeconds` |

  Without HP there is no evidence of damage, so the unknown-HP timeout is only an upper bound against unhittable
  targets. A monster that steps back during a long fight gets a fresh approach window, but coming back into range is not
  progress, so a target bouncing in and out of range stays bounded by the in-range timeout.

**Distance evaluation**: Chebyshev (default; a diagonal tile step costs 1), Euclidean or Manhattan; positions on different
maps have no distance.

**Advisor**: `IDecisionAdvisor` re-runs the engine whenever the game state or tracking changes and shows the
recommendation on the dashboard ("Current target … (advisory)") while no hunt runs. It executes nothing; the Hunting
Engine owns the real decision loop and calls `IDecisionEngine` directly.

## Hunting Engine (Module 8)

The Hunting Engine owns the hunting state machine (spec §7). Active states are **Searching, Targeting, Attacking,
Recovery**. *Recovery* means post-combat recovery (post-kill pause, healing, resting); faults go to the separate *Error* state.

**Permitted transitions** (everything else is rejected; all 64 pairs are tested). ➕ marks additions that fill gaps in spec §7.2:

| From | To | When |
|---|---|---|
| Idle / Stopped ➕ | Searching | Start (Stopped → Searching allows a restart) |
| Searching | Targeting | target acquired |
| Searching | Recovery ➕ | healing / rest needed |
| Targeting | Attacking | target within attack range |
| Targeting | Searching ➕ | target lost |
| Targeting | Recovery ➕ | healing needed while approaching |
| Attacking | Recovery | target killed (post-kill pause) or healing needed |
| Attacking | Targeting ➕ | target moved out of range / switched to a distant target |
| Attacking | Searching ➕ | target lost (vanished without evidence of a kill) |
| Recovery | Searching | recovered, nothing to fight |
| Recovery | Targeting / Attacking ➕ | recovered while a target is engaged |
| active | Paused | Pause (the state is remembered) |
| Paused | the remembered state | Resume |
| active, Paused, Error | Stopped | Stop |
| active | Error | game unavailable beyond the grace period, player dead, or internal fault |
| Error | Searching ➕ | automatic recovery (game back / fault retry), limited attempts |

**Coordination.** Every tick (`TickIntervalMilliseconds`, via `PollingWorker`) the engine calls `IDecisionEngine` with its
own `DecisionMemory` and maps the action to a state: UseHealing/Rest → Recovery, Search → Searching,
Approach → Targeting, Attack → Attacking. Multi-step moves (Searching → Targeting → Attacking) are taken one validated step
at a time and reported together. When the engaged target dies or disappears, `EngagementOutcomes` classifies the end of
the engagement from evidence only (D56):

| Evidence | Outcome |
|---|---|
| Seen dead / HP 0 while **Attacking** (or last seen with HP 0, then vanished) | **Confirmed kill** |
| Vanished while Attacking, game state available on this and the previous tick, last known HP unknown or ≤ `VanishedKillMaxHpRatio` | **Probable kill** |
| Vanished or died while not Attacking; game state unavailable while engaged (even if the tracker has not dropped the target yet); vanished around an unavailable game state or after a pause; last known HP above the threshold | **Lost** |

A target switched away from or abandoned while still alive is none of these. Confirmed and probable kills are followed by
`PostKillRecoverySeconds` of Recovery (healing is still allowed); a lost target is not.

**Output.** `CommandIssued` publishes `HuntingCommand`s: `Execute(action, target)` or `Halt` (on Pause, Stop and Error).
Repeated identical commands are not re-issued. The Automation Engine executes them; each command carries the issuing
snapshot's `Sequence`, so a late, older command is ignored (D64).

**Error recovery.** Game unavailable during a hunt: wait `GameUnavailableGraceSeconds`, then Error; recovered automatically
once the game is back. Internal fault: Error, retried after `ErrorRetryIntervalSeconds`. Player death: Error until the user
acts. Automatic attempts are limited by `MaxRecoveryAttempts` (reset by a successful attack); when exhausted the session stops.

**Statistics.** Every engagement that ends during the hunt is counted in exactly one of `ConfirmedKills`,
`ProbableKills`, `TargetsLost` (died or disappeared, classified before the decision) or `TargetsAbandoned` (the decision
left a target that was still alive and tracked: stuck, leash, outscored/switched, no longer eligible; D69).
`EstimatedKills` = confirmed + probable is computed only, never stored. Targets acquired = the four counters + the current
target + engagements cut short by Stop, an error or a recovery. Active time excludes pauses and errors.

## Automation Engine (Module 9)

```
IHuntingEngine ──CommandIssued──► AutomationEngine ──► IInputController (Win32 SendInput)
      ▲                                │  reads: IWindowTracker (client area, live foreground check),
      │                                │         IGameStateProvider (player), IMonsterTracker (target position),
UI ──► IHuntingSessionController       │         ScreenProjection (world → screen)
      (Start / Pause / Resume / Stop)  └─► AutomationSnapshot ──► dashboard "Automation" row
```

| Command | Input |
|---|---|
| Attack | Left-click the monster's body: its projected feet raised by `TargetClickOffsetY`; repeated every `AttackRepeatMilliseconds` using the latest tracked position |
| Approach | Left-click the ground `ApproachStopShortTiles` before the monster (a move click); repeated every `MoveRepeatMilliseconds` |
| Search | Left-click the corners of a patrol square (`SearchRadiusTiles`) around where searching began; the next corner when reached or timed out |
| UseHealing | Press `Keys:Heal`, again every `HealRepeatMilliseconds` while requested |
| Rest | Press `Keys:Rest` once |
| Halt | Cancel input in progress; held buttons/keys are always released |

**Safety guards (not configurable).** Input is sent only while the game window is the foreground window (checked live
before each input) and not minimized. Clicking any other window, including the dashboard, stops input. Clicks
beyond the client area are pulled back inside it along the direction from the player. Inputs are at least
`MinInputIntervalMilliseconds` apart. A key that is not configured is skipped and reported, never guessed.

**Input method.** Documented `SendInput` only: absolute mouse coordinates over the virtual desktop, keys by scan code.
No hiding that input is synthetic, no drivers, no hardware emulation, no randomized timing. If Windows rejects input
(typically an elevated game and a non-elevated app), the status becomes `Faulted` with an explanation and is retried
after `FaultBackoffSeconds`.

**Shared projection.** World ↔ screen mapping is `Abstractions.Geometry.ScreenProjection`, bound once from the top-level
`ScreenProjection` section and used by both Detection (screen → world) and Automation (world → screen).

**Lifecycle.** The Automation module has the highest order (900), so it starts last and shuts down first: input stops
before anything else on exit.

## UI Dashboard (Module 11)

The App project is both the UI and the composition root. View models observe services only through `Abstractions`
interfaces and marshal events with `IUiDispatcher`.

```
MainWindow ── DashboardViewModel ──► every module's snapshot + Changed event (read-only)
   │                │                IHuntingSessionController (Start/Pause/Resume/Stop)
   │                ├──► ProcessSelectionViewModel ──► IProcessMonitor.SelectProcess / ClearSelection (game instance)
   │                │                                  IWindowCandidateProvider (window titles), IHuntingEngine (lock)
   │                ├──► IThemeService (WpfThemeService)     ──► Application.ThemeMode + Themes/{Light,Dark}.xaml
   │                └──► ISettingsDialog (WpfSettingsDialog) ──► SettingsWindow ── SettingsViewModel
   │                                                                   ├──► ISettingsService (UserSettingsService)
   │                                                                   └──► IWindowCandidateProvider (window picker)
   └── Themes/Styles.xaml (shared styles; colours are DynamicResources from the active palette)
```

**Layout.** Header (title, application status, theme toggle, Settings) → Hunting card (state, target, kills, runtime,
automation) → Start/Pause/Resume/Stop → "Game connection" (process, game-instance selector, window, memory, game state,
monsters; collapsible) → activity log (level-coloured, Clear).

**Game-instance selection (spec 6.3, D57).** When several processes match the configured names, `IProcessMonitor`
reports `SelectionRequired` and no game data flows. The selector (shown only with more than one candidate) lists each
instance (PID, start time, window title matched by PID, restricted flag); *Select* calls `SelectProcess`, *Clear* calls
`ClearSelection`. Both are disabled while a hunt is active or paused, so the game is never switched under a running hunt.
The choice lives in the process monitor (process ID + start time) and is dropped when that process exits; with one
instance left, it is selected automatically. Window choice within the process stays automatic.

**Status indicators.** Module 10's `HealthRules` (Abstractions) classify each snapshot as Inactive/Good/Warning/Error;
`StatusTones` only maps that level to a palette brush (`StatusDot` style). The runtime status monitor uses the same
rules, so the dashboard and the Diagnostics window always agree (D60).

**Diagnostics window.** A separate, modeless window (`WpfDiagnosticsDialog`, one instance) with `DiagnosticsViewModel`:
module health, the performance table, warnings and errors (Clear), hunting statistics and ended sessions, and the
diagnostic report (Copy / Save via `IReportExport`). The main dashboard only adds the confirmed kill rate.

**Theme.** System (follows Windows' app mode, live), Light or Dark. Standard controls and the title bar use WPF's
built-in Fluent theme (`Application.ThemeMode`, experimental in .NET 10; suppressed in one place, D47); the app's own
colours come from two palettes with identical keys (tested).

**Settings.** Configuration is `appsettings.json` (shipped defaults) plus `%LOCALAPPDATA%\LineageClassicHunter\usersettings.json`
(the user's overrides). The panel stores only values that differ from the defaults, validates the combined result with
the same validators as startup (`CompositionRoot.ValidateSettings`) before writing, and writes atomically. Saved values
apply at the next start (modules read settings once); the theme applies immediately. Structured settings (memory
fields/collections, detection templates) remain in `appsettings.json`.

## Testing strategy

| Level | Where | What is real |
|---|---|---|
| Unit | `tests/<Module>.Tests` | One module; collaborators are fakes of `Abstractions` interfaces |
| OS integration | WindowsIntegration, MemoryInspection, Detection, Automation tests | Real Win32 calls against the test's own process/windows (never another process; one zero-distance SendInput) |
| System integration | `IntegrationTests` | The whole container built by `CompositionRoot` from the shipped settings |
| Architecture | `Architecture.Tests` | Dependency rules, module contracts, no circular references |

**System integration harness.** `HunterHost` registers edge replacements *before* the composition root (the modules
use `TryAdd`, so these win) and changes nothing else. *How the world reaches the application* is chosen per test
(`WorldExposure`, combinable, D58):

```
ScriptedWorld (IGameStateDataProvider, priority 1000) ──► Game State ─► Tracking ─► Decision ─► Hunting ─► Automation
      ▲  hits / moves / heals                                                                              │
      └──────────────── RecordingInputSender (replaces the SendInput sender; decodes raw INPUT events) ◄───────┘
FakeGameWindow (IWindowTracker): the game window, always "foreground" unless a test says otherwise
FakeNativeProcessApi (INativeProcessApi, Windows Integration's lowest layer): a controlled process list, e.g. two game
                     instances, under the real ProcessMonitor (process-selection tests; IVT, D57)
```

| Exposure | What replaces the game | Real modules exercised |
|---|---|---|
| `Direct` | `ScriptedWorld` as a priority-1000 `IGameStateDataProvider` | Game State (merge/validation) and everything after it |
| `MemoryPlayer` / `Memory` | `GameMemoryImage`: a native block **in the test process**, laid out like game data (player structure behind a pointer; a pointer table of monster structures with null free slots); configured with absolute pointer paths, process name = the test process | `ProcessMonitor` (real Process API), `MemoryInspector` (`OpenProcess` + `ReadProcessMemory`, pointer resolution, validation, collections), `MemoryDataProvider`, then everything after it |
| `Screen` | `SyntheticScreen` replaces only `IScreenCapture`: frames with each living monster's sprite where `ScreenProjection` puts it; the sprites are written as template PNGs and loaded through `Detection:Templates` | `MonsterDetector` (OpenCV template matching, projection), visual tracks and fusion in `MonsterTracker` |

The window (`FakeGameWindow`) and the input queue (`RecordingInputSender`) are always replaced; with `Memory | Screen`
every module of spec 5.1 runs for real. Only the test process's own memory is read, and the slot layout guarantees a
concurrent read never sees a present monster missing (the tracker treats missing as gone).

The scripted world converts each click back to a world position with the application's own `ScreenProjection`: a
click on a monster's feet hits it, any other click moves the player. A hunt therefore only succeeds if the whole chain,
including click geometry, is correct.

## Logging & Monitoring (Module 10)

```
IHuntingEngine ─┐ (Changed: transitions, statistics)
IAutomationEngine ─┤ (Changed: inputs, Faulted)        HuntingActivityObserver ──► IActivityLogger (ActivityLogger)
IGameStateProvider ┘ (Changed: Unavailable ↔ available)                                   │  ├─► ILogger "LineageClassicHunter.Activity"
                                                                                            │  │      └─► Serilog: file, activity feed (source "Activity"), ErrorCollectingSink
                                                                                            │  └─► Recorded event
IHuntingEngine (Changed) ───────────────────────────────► HuntingStatisticsMonitor ◄────────┘
Every ILogger warning/error (any module) ──► ErrorCollectingSink (IErrorLog, Infrastructure.Logging)
```

- **Observation only** (spec 5.1): Module 10 subscribes to the modules' public events; no module references it. A
  failure while recording is caught and logged; it never reaches the module that raised the event.
- **Activity records** are derived from snapshots: lifecycle transitions; the Hunting Engine's counter changes
  (confirmed kill, probable kill, lost, engaged/switched, never re-detected); a target dropped while alive without an
  outcome = *abandoned* (with the engine's reason); an input sent while executing UseHealing/Rest; the automation status
  turning Faulted; the game state entering/leaving Unavailable.
- **One line per event** (D59, decision N): the Hunting Engine's transition/outcome lines and the Automation Engine's
  "input blocked" line are Debug; the activity records are the user-facing Information/Warning lines.
- **Statistics** use the Hunting Engine's counts and active time unchanged; time to kill, paused time, abandoned
  targets, healing/rest presses and recoveries come from activity records, errors per cause from the engine's transitions.
  Records count by their timestamp: one delivered just after Stop but timestamped before it still counts for that
  session (its history entry is refreshed); one from before a session started does not count in it.
- **Lifecycle**: order 100, the lowest, so Module 10 starts first and shuts down last (it records the hunt being
  stopped during shutdown).

**Part 2 (C6): runtime status, performance, diagnostics.**

```
IPerformanceSource (each module's lifecycle class) ── pulled every SampleIntervalSeconds ──► PerformanceMonitor ─► PerformanceSnapshot
   └─ PollingWorker.Metrics / OperationRecorder (Hosting): runs, failures, last/avg/max, overruns  + process CPU/memory/GC (probe)
Every module's Changed event ──► RuntimeStatusMonitor ── HealthRules ──► RuntimeStatus (ModuleHealth per module, Overall)
RuntimeStatus + PerformanceSnapshot + IErrorLog + statistics + activity + configuration ──► DiagnosticsProvider ─► DiagnosticReport
```

- **Pull, not push** (D60, decision F): modules expose their own timings as `IPerformanceSource`; they never reference
  Module 10, and without it nothing changes. Polling modules report their `PollingWorker`'s metrics; the event-driven
  Tracking and Decision modules time their updates with the same `OperationRecorder` (Hosting).
- **Persistent overruns**: a source whose "Overruns" counter grows in `OverrunWarningSamples` consecutive samples gets a
  warning (logged once until it recovers). A source that fails to report is isolated and listed as a warning.
- **No dependency cycle**: the application manager depends on every module, so the runtime status monitor takes it as
  `Lazy<IApplicationManager>` (a direct dependency would deadlock the container; guarded by a test with a timeout).
- **Report privacy**: configuration is summarised by names and counts (never memory paths or offsets); paths under the
  user profile are shortened to environment-variable form.

## Application lifecycle

`ApplicationManager` owns the application lifecycle (not the hunting lifecycle, which belongs to the Hunting Engine).

```
Created ──► Starting ──► Running ──► Stopping ──► Stopped (terminal)
   │           │  │                     ▲
   │           │  └──► Faulted ─────────┤
   │           └── (cancelled) ─────────┤
   └────────────────────────────────────┘
```

- Modules initialize in ascending `Order` (then name) and shut down in reverse.
- A failed module initialization rolls back the modules already initialized and leaves the state `Faulted`.
- Shutdown failures are isolated per module and logged.
- Lifecycle calls are serialized; duplicate starts are rejected. `StopAsync` is idempotent.
- The WPF `App` keeps the main window open until `StopAsync` finishes (bounded by
  `Application:ShutdownTimeoutSeconds`), then disposes the container, which flushes the logs.

## Logging

- All components log through `Microsoft.Extensions.Logging.ILogger<T>` with source-generated `[LoggerMessage]` methods.
- Serilog is the only provider. Sinks: a rolling daily file in `%LOCALAPPDATA%\LineageClassicHunter\logs`,
  the debugger output, and `InMemoryActivitySink`, which backs `IActivityFeed` for the dashboard.
- Settings live in the `ApplicationLogging` section of `appsettings.json`.
- Global handlers log unhandled dispatcher, AppDomain and unobserved task exceptions.

## Threading

- View models never touch the WPF dispatcher directly; they use `IUiDispatcher`.
- Services raise events on any thread; the dashboard marshals them with `IUiDispatcher.Post` (non-blocking).
- Services publish change events *after* releasing their lock (so a subscriber can never deadlock them), which means two
  events can arrive out of order. View models therefore ignore a snapshot whose `Sequence` is not newer than the one
  they show (hunting, automation, game state, tracking, decision; D61). The Automation Engine does the same for
  hunting commands: each `HuntingCommand` carries the issuing snapshot's `Sequence`, a command not newer than the last
  one applied is ignored, and a direct Halt (Pause/Stop) raises that bar to the engine's current sequence (D64).
- Library code uses `ConfigureAwait(false)`.

## Audit corrections (C1-C10)

After phase 10, an audit against the specification led to these corrections (each approved, built, fully tested and
documented before the next):

| Correction | Module(s) | What changed | Decisions |
|---|---|---|---|
| C1 | Decision | Stuck detection against a progress baseline; configurable limit for in-range targets with unknown HP | D55 |
| C2 | Hunting, UI | Confirmed kills, probable kills and lost targets counted separately | D56 |
| C3 | Windows Integration, UI | Runtime game-instance selection on the dashboard | D57 |
| C4 | Tests | System tests through the real boundaries (process memory, synthetic screen) | D58 |
| C5 | Logging & Monitoring | Activity Logger, Error Logger, Hunting Statistics | D59 |
| C6 | Logging & Monitoring, all modules, UI | Performance and runtime status monitoring, diagnostic information, Diagnostics window | D60, D61 |
| C7 | Detection, Game State, UI | Screen Analysis Data Provider, HP/MP pair merge, value sources | D62 |
| C8 | Game State, Monitoring, UI | Visual state verification on raw contributions | D63, D64 |
| C9 | Tracking | Time-based ageing of visual-only tracks; accepted decisions recorded | D65-D67 |
| C10 | Docs | Final consistency pass (spec 13.6) | - |

The final audit then found three issues, fixed with approval: the shipped `appsettings.json` named a real game, so tests
identified the live client (H1; it ships `[]` again, a test enforces it, and the README points to the user settings);
the HP baseline did not follow regeneration (M2, D68); and targets left while alive were not counted (M1, D69).

Concurrency fixes found by repeated full-suite runs along the way: automation status after a halt (C4), a lost target
during a game outage (C3), view models ignoring out-of-order snapshots (D61), a dependency-injection cycle (C6), stale
hunting commands after Pause/Stop (D64) and late activity records (C8).

## Screen-only play and calibration (after the audit)

The first real-client run showed that the protected client denies memory reads, so no source supplied the player's
position and the Decision Engine (rightly) refused to act. Two additions, approved by the user:

- **Player-relative mode** (D70). `GameState:PlayerRelativeWhenPositionUnknown` (off by default): after merging and
  validating, if no provider supplied a position and the game window is available, the Game State Provider sets
  `Player.Position = PlayerRelative.Origin` and `ValueSources.Position = GameDataSourceKind.PlayerRelative`. Detection
  projects monsters relative to that origin (the screen anchor), so distances, attack range and Automation's clicks
  (which project back the same way) work unchanged. No module other than the Game State Provider knows about it.
  Limitation: the coordinates move with the player, so a monster shifting more than `Tracking:GateDistance` between
  detection frames gets a new track (counted as lost). Verified end to end by
  `BoundaryIntegrationTests.ScreenOnly_*` (process found through the real Windows Integration, memory off, monsters
  only on the synthetic screen, realistic walking speed).
- **Screen calibration** (D71). `IScreenCalibration` (Abstractions/Detection, implemented in Detection) captures the game
  window with the detection's own capture, saves crops as templates and estimates a bar's HSV range with OpenCV, so the
  App needs no OpenCV. The App's calibration window writes `Detection:Templates` and `ScreenAnalysis:Bars` through
  `ISettingsService` (validated by the application's validators) via `CalibrationSettingsWriter`. Because saved settings
  apply only after a restart, the dashboard now keeps a persistent restart notice (`PendingRestartText`) after any save.

## Decision log

| # | Decision | Rationale |
|---|----------|-----------|
| D1 | All contracts live in one `Abstractions` project, one namespace per module | Prevents circular dependencies by construction without needing about 20 contract projects |
| D2 | Module interfaces are provisional (no members) in Phase 1 | Phases 2–8 each own their contract design; avoids speculative APIs and premature functionality |
| D3 | Module projects are created in their own phase | No empty placeholder projects; the convention is documented above |
| D4 | No `Microsoft.Extensions.Hosting`; the M.E. DI/Configuration/Options/Logging packages are used directly | Smallest dependency set; `ApplicationManager` owns the lifecycle as the spec requires |
| D5 | Hand-written MVVM helpers (`ObservableObject`, `IUiDispatcher`) and hand-written test fakes | No packages outside the approved stack |
| D6 | xUnit v3 on Microsoft.Testing.Platform (`global.json` → `test.runner`) | Current xUnit; the .NET 10 SDK requires opting in to MTP for `dotnet test` |
| D7 | Per-Monitor V2 DPI awareness, `asInvoker` | Physical-pixel coordinates for later Win32/OpenCV work; elevation is not assumed |
| D8 | Central Package Management (`Directory.Packages.props`), warnings as errors | One place for versions; keeps the build clean |
| D9 | Microsoft.Extensions packages pinned to 10.0.x | Matches the .NET 10 runtime (11.0.x targets .NET 11) |
| D10 | Game identification is configuration-driven; no process or window names are hard-coded | The game's identifiers were not provided; they also change between clients and regions |
| D11 | Windows Integration polls instead of using event hooks | Deterministic, testable, one code path (see the Windows Integration section) |
| D12 | Module implementation types are `internal`; only interfaces, settings and DI entry points are public | Modules can only be used through their contracts (enforced by an architecture test) |
| D13 | A module registers its own `IApplicationModule` in its DI extension (two lines, without `Core.AddApplicationModule`) | Keeps the module dependent on Abstractions only |
| D14 | Memory sessions request only `PROCESS_QUERY_INFORMATION \| PROCESS_VM_READ` | Read-only by construction; a denial is reported (`AccessDenied`) and never circumvented |
| D15 | The memory layout (fields as pointer paths + type + Min/Max) is configuration, not code | Offsets are discovered by the user and change with game updates |
| D16 | `ScanValue` keeps integers exact instead of using `double` | A double cannot represent every 64-bit integer; found by a real-memory test |
| D17 | `PointerPath`, `BytePattern` and `ScanValue` parsing lives with these value types in Abstractions | They are data-contract value types (like `Guid.Parse`), shared by the module, the app config and tools |
| D18 | Memory Inspection duplicates a few kernel32 P/Invoke declarations already in Windows Integration | Modules must not reference each other; a shared interop project can be introduced if duplication grows |
| D19 | MemoryLab is a separate tool project that uses only Module 3's public DI entry point and interfaces | Analytics are usable without running the WPF app; no UI coupling |
| D20 | Module 4's project/namespace is `GameStateProvider`, not `GameState` | A `LineageClassicHunter.GameState` namespace would hide the `GameState` model type for all `LineageClassicHunter.*` code |
| D21 | Memory fields map to game state by naming convention (`GameStateFieldNames`) | No second mapping file to maintain; analysis-only fields simply use other names |
| D22 | Providers are pulled (`Collect`) by a polling manager, not pushed | One deterministic merge per tick; the providers stay trivial snapshots of upstream modules |
| D23 | The data source (Live / Simulation) is chosen at composition time | Live and simulated providers are never mixed in one state |
| D24 | ~~The polling loop is duplicated in four modules~~. **Resolved (approved)**: the loop lives once in `Infrastructure.Hosting.PollingWorker`; the four modules compose it | Removes about 300 lines of duplicated lifecycle code; the dependency rule now allows modules to reference `Infrastructure.Hosting` |
| D25 | Memory collections (tables of structures) extend Module 3's contracts additively (`Collections` init property, `IMemoryDataReader.ReadCollections`) | Monster lists come from memory; existing callers are unaffected |
| D26 | OpenCV binding: OpenCvSharp4 (Apache-2.0), referenced only by the Detection module | Permissive licence; enforced by an architecture test |
| D27 | Visual detections are fused at Tracking, not via `IScreenAnalysisDataProvider` | Avoids a Game State ↔ Detection dependency cycle (see above) |
| D28 | Capture via GDI desktop DC, not Windows.Graphics.Capture | Plain P/Invoke, no WinRT projection; limitation: only visible windows |
| D29 | Tracking is event-driven and has no polling loop | Updates exactly when its inputs change; avoids a fifth copy of the loop |
| D30 | `MonsterDetector.Current` is lock-free (volatile immutable snapshot) | A detection pass can take tens of ms; readers (UI, tracker) must not wait |
| D31 | The decision engine is pure; its memory is explicit input/output (`DecisionMemory`) | Reproducible, testable decisions; the Hunting Engine owns where the memory lives |
| D32 | `IDecisionEngine` and `IDecisionAdvisor` added next to the spec's `ITargetSelector` | Action determination is a separate responsibility from target selection; the advisor makes rules visible before Phase 7 |
| D33 | Default distance metric is Chebyshev | Tile-based movement where diagonal steps cost one move |
| D34 | `PollingWorker` is composed by modules (not a base class) | Follows "prefer composition over inheritance" (CLAUDE.md §3) |
| D35 | The spec's transition list is extended (➕ rows above) rather than changed | Every spec transition is kept; the additions cover target loss, mid-fight recovery, restart and automatic recovery |
| D36 | "Recovery" = post-combat recovery; faults use "Error" | The spec's Attacking → Recovery → Searching cycle implies post-combat recovery |
| D37 | Lifecycle commands return `HuntingCommandResult` instead of throwing | Invalid UI commands are normal user actions; they are rejected, logged, and change nothing |
| D38 | The engine publishes `HuntingCommand`s but executes nothing | Execution and input belong to the Automation Engine (Phase 8) |
| D39 | ~~Dashboard Start/Pause/Resume/Stop stay disabled in Phase 7~~. Enabled in Phase 8 via `IHuntingSessionController` | The spec places control integration in Phase 8 |
| D40 | Control scheme (user decision): attack = click the monster, move = click the ground; heal/rest keys configurable | Matches how the game is played; keys differ per player setup |
| D41 | Projection moved to `Abstractions.Geometry.ScreenProjection`; config `Detection:Projection` → top-level `ScreenProjection` | Detection and Automation must use the same mapping; one source of truth |
| D42 | Input is sent only to the foreground, non-minimized game window, checked live | Safety: focusing any other window stops input immediately |
| D43 | `PollingWorker` gained an async overload with a stop token | Input with hold delays must be awaitable and cancellable |
| D44 | Keys are sent by scan code with SendInput | Games commonly read scan codes; still the documented API |
| D45 | Disposables registered both directly and via factory must tolerate double `Dispose` | The DI container disposes factory-returned instances too (found by tests) |
| D46 | User settings are a JSON override layer in `%LOCALAPPDATA%`, storing only values that differ from `appsettings.json` | Survives rebuilds/reinstalls; later edits of `appsettings.json` still apply to everything the user did not change |
| D47 | Fluent `Application.ThemeMode` for standard controls despite WPF0001 (experimental) | Built into WPF; themes every control and the title bar in both modes; the suppression is confined to `WpfThemeService` |
| D48 | Settings apply on restart (no live reconfiguration) | Modules bind `IOptions<T>` once; live reload would require `IOptionsMonitor` in every module, a cross-module change |
| D49 | Settings panel validates with the startup validators (`CompositionRoot.ValidateSettings`) | One source of truth for validity; a saved file can never fail the next start |
| D50 | Window selection via a new additive contract `IWindowCandidateProvider` (Windows Integration) | Window enumeration belongs to Module 2, not the UI; no existing interface changed |
| D51 | Collection overrides cannot remove items defined in `appsettings.json` (reported as an error) | Configuration layers merge item by item; an override can change or add items only |
| D52 | System tests replace only the edges (window, game, OS input) and build everything else with the real composition root | Tests the shipped wiring and settings, not a test-specific assembly of modules |
| D53 | `Automation` grants `InternalsVisibleTo` to `IntegrationTests` (for `IInputSender`) | The SendInput sender is internal by design; the alternative, making it public, would widen the module's API |
| D54 | A failing game-state provider is reported as a **Warning** (was Error) | Found by integration testing: one broken supplementary provider kept the state Partial and stopped hunting although the main provider's data was complete and valid. A failing sole provider still leaves core data missing, so the state is not Ready |
| D55 | Correction C1 (approved): stuck detection measures progress against a baseline (`TargetLock.BaselineHpRatio` / `BaselineDistance`, renamed from `LastHpRatio` / `LastDistance`); new `TargetLock.LastInRangeAt` (optional, trailing) and `Decision:UnknownHpAttackTimeoutSeconds` (default 60 s, `0` = off) | Found by the audit: progress was compared tick to tick, so slow approaches never counted, and a target in range with unknown HP was abandoned after 8 s although being attacked. `LastInRangeAt` was added during implementation: without it, an unknown-HP monster stepping back after a long fight was abandoned instantly |
| D56 | Correction C2 (approved): `HuntingStatistics.Kills` renamed to `ConfirmedKills`; added `ProbableKills`, `TargetsLost` (trailing, defaults 0) and computed `EstimatedKills`; `Hunting:VanishedKillMaxHpRatio` (0.5) | Found by the audit: every vanished target counted as a kill, including a transiently unavailable game state and monsters leaving the object list. The three counts are exclusive, and probable kills are never counted as confirmed |
| D57 | Correction C3 (approved): runtime game-instance selection on the dashboard via a separate `ProcessSelectionViewModel` that calls the existing `IProcessMonitor.SelectProcess` / `ClearSelection` (no contract change); `WindowsIntegration` grants `InternalsVisibleTo` to `IntegrationTests` (for `INativeProcessApi`) | Found by the audit: `SelectProcess` had no caller, so with several game instances `SelectionRequired` was a dead end. A separate view model keeps the dashboard focused; selection is locked during a hunt. While testing C3, a C2 race was found and fixed: a target still tracked when the game state became unavailable was dropped unclassified; it is now counted as lost |
| D58 | Correction C4 (approved): system tests through the real boundaries via `WorldExposure` (`GameMemoryImage` in the test's own process; `SyntheticScreen` replacing `IScreenCapture`); `Detection` grants `InternalsVisibleTo` to `IntegrationTests` | The audit found the Process → Memory → Game State and Detection → Tracking boundaries were never tested together. Repeated full runs then exposed a Phase 8 race, fixed here: an input completing just as Halt/Stop arrived re-marked the automation status `Executing` (with no command); the input is still counted, but the Halt status now stands |
| D59 | Correction C5 (approved, decisions D/E/N): Module 10 part 1. New module project `LineageClassicHunter.Monitoring` (order 100; Abstractions + Hosting only) with the finalized `IActivityLogger` (`ActivityRecord`, `ActivityKind`) and `IHuntingStatisticsMonitor`; the Error Logger `IErrorLog` is a Serilog sink in Infrastructure.Logging (`ApplicationLogging:ErrorLogCapacity`); module transition lines moved to Debug | The audit found Module 10 incomplete (`IActivityLogger` was an empty placeholder). Records are produced by observing the modules (spec 5.1), so no module depends on Module 10. Statistics reuse the Hunting Engine's counts so nothing is counted twice |
| D60 | Correction C6 (approved, decisions F/G): Module 10 part 2. `IPerformanceSource` implemented by every module's lifecycle class (pull model) with `PollingWorker.Metrics` / `OperationRecorder` in Hosting; `IPerformanceMonitor`, `IRuntimeStatusMonitor` and `IDiagnosticsProvider` in Monitoring; the health classification moved from the App's `StatusTones` into `HealthRules` (Abstractions) so the dashboard and the runtime status share one definition; a modeless Diagnostics window | Completes Module 10 (performance monitoring, runtime status, diagnostic information). `HealthRules` live in Abstractions rather than inside the Monitoring module because both the UI and Module 10 need them and modules expose no public implementation types |
| D61 | View models ignore out-of-order snapshots by `Sequence` (dashboard and game-instance selector) | Found by C6's repeated full-suite runs: a hunting tick committed just before Stop could deliver its "Searching" event after Stop's "Stopped", leaving the selection locked and the dashboard showing a running hunt. Publishing under the services' locks would risk deadlocks with subscribers, so consumers discard stale snapshots instead |
| D62 | Correction C7 (approved, decisions H/I/P): Screen Analysis Data Provider in the Detection project (bars as percentages on a 0–100 scale, `Player.Dead` indicator, own worker, priority 50); the merge takes HP/MaxHp and MP/MaxMp as complete, plausible pairs from one provider; additive `GameState.ValueSources` | Spec 2.1.D / 5.1: OpenCV supplies visual information to the Game State Provider. A per-value merge could combine memory HP with a screen maximum of 100; pairs make every ratio come from one source. No `PlayerState` change was needed |
| D63 | Correction C8 (approved, decisions J/L): visual state verification on the raw contributions before the merge; additive `GameState.Verification` (`VisualVerification`, `FactVerification`, `VerificationStatus`); a mismatch is a debounced Warning (`GameState:VisualVerification`); `ActivityKind` gained `VerificationMismatch` / `VerificationRestored` (appended); `HealthRules`: Ready with a mismatch = Warning | Spec 2.1.D "visual state verification". Comparing merged values would let a source agree with itself; debouncing ignores bars animating behind value changes; reporting instead of overriding keeps memory authoritative while making a wrong offset visible |
| D64 | `HuntingCommand.Sequence` (additive, trailing, default 0) stamped by the Hunting Engine; the Automation Engine ignores commands older than the last applied one or the last Halt | Found by C8's repeated full-suite runs (a Phase 10 pause test failed once): a tick's Attack command committed just before Pause could be delivered after the Halt, so input continued during the pause. Same out-of-order delivery as D61, here a safety issue; the regression tests fail without the fix |
| D65 | Correction C9 (approved, decision M): visual-only tracks also age by time (`Tracking:MaxVisualTrackAgeSeconds`, 3 s); the Tracking module gets a maintenance timer (`AgeingIntervalMilliseconds`, 500 ms) that runs the normal update (amends D29) | Found by the audit: a visual track only aged on new Ok frames, so when detection stopped (window not in the foreground) stale tracks stayed on the dashboard; without an event nothing would trigger the ageing |
| D66 | Accepted (C9): the two `ScreenProjection` validators (Detection, Automation) are kept | Both only call the shared `ScreenProjection.Validate()`, so the rules exist once. A single class is not possible: `IValidateOptions` may not live in Abstractions (BCL only) and modules may not reference each other |
| D67 | Accepted (C9): the dashboard view model observes every module through its Abstractions contract (many constructor dependencies) | Spec 5.1 forbids the UI *controlling* internal modules; it observes snapshots only, and every control goes through `IHuntingSessionController` and `IProcessMonitor`'s public selection methods. An aggregating façade would duplicate the modules' snapshots without removing a real dependency |
| D68 | Audit finding M2 (approved option: follow up + net-loss cap): the HP baseline follows regeneration upward; `Decision:ProgressHpRatio` (0.02) is the damage threshold; `Decision:NetProgressTimeoutSeconds` (24) abandons a target in range without net damage; `TargetLock` gains `NetHpReference`/`NetReferenceAt` (additive) | Replaces part of D55: a healed target was abandoned after 8 s although every hit landed; the net clock keeps the protection against a target that heals as fast as it is hit. The C1 test asserting the old rule was replaced by tests for both cases |
| D69 | Audit finding M1 (approved option: new counter): `HuntingStatistics.TargetsAbandoned` (additive, default 0) counts targets the decision left while alive and tracked; the statistics monitor reports the engine's count instead of deriving it from activity records | Every ended engagement is now in exactly one counter; switches were previously counted nowhere and the derived count missed them |
| D70 | Approved (screen-only play): `GameState:PlayerRelativeWhenPositionUnknown` (default false) assumes the player at `PlayerRelative.Origin` when no source supplies a position and the window is available; new `GameDataSourceKind.PlayerRelative` (additive) marks it in `ValueSources` | The real client denies memory reads, so the hunt could never start; a fallback after the merge keeps every real position source in charge and needs no change in Detection, Tracking, Decision or Automation |
| D71 | Approved (screen calibration, option: capture tool): `IScreenCalibration` contract in Abstractions/Detection, implemented in Detection; App calibration window writes templates and bars to the user settings; persistent restart notice on the dashboard | Keeps OpenCV inside Detection and uses the same HSV conversion as the screen analysis; saved settings were easy to mistake for active ones (the transient notice was overwritten by the next hunt command) |
