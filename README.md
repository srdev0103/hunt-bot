# Lineage Classic Hunter

A modular Windows desktop application (C# / .NET 10 / WPF) for Lineage Classic hunting automation.
Requirements: [MASTER_DEVELOPMENT_SPECIFICATION.md](MASTER_DEVELOPMENT_SPECIFICATION.md).
Architecture and rules: [docs/architecture.md](docs/architecture.md).

## Current status: Phase 3 (Memory Inspection) complete

| Area                                                                              | Status                                               |
| --------------------------------------------------------------------------------- | ---------------------------------------------------- |
| Phase 1: solution, WPF, DI, Application Manager, logging, dashboard, tests        | Done                                                 |
| Phase 2: game process identification, window tracking, status reporting          | Done (configuration-driven)                          |
| Phase 3: read-only memory sessions, pointer paths, field reading and validation   | Done (layout is configuration-driven)                |
| Phase 3: memory analytics (value/next scan, signatures, pointers, snap/diff)      | Done (`memlab.exe`)                                  |
| Remaining module interfaces                                                       | Established (provisional; finalized in their phases) |
| Game State, Detection, Tracking, Decision, Hunting, Automation                    | **Not implemented** (Phases 4–8)                     |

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
| `MemoryInspection:Enabled`                       | `true`                   | Live memory inspection on/off                           |
| `MemoryInspection:PollingIntervalMilliseconds`   | `250`                    | Field read interval (50–10000)                          |
| `MemoryInspection:OpenRetryIntervalSeconds`      | `5`                      | Wait before retrying a refused attach                   |
| `MemoryInspection:Fields`                        | `[]`                     | `{ Name, Path, Type, Length?, Min?, Max? }` per field   |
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
