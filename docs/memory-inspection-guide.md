# Memory Inspection: How It Works and How to Use It

This guide explains the Windows mechanisms behind Module 3 and walks through the workflow for turning
"a number I see in the game" into a stable, configured field the application reads every 250 ms.

Everything described here is **read-only**: sessions are opened without write or code-execution rights.

---

## 1. Windows concepts

### Virtual address space
Each process has its own private virtual address space. A 64-bit process's user-mode addresses go up to
`0x7FFF_FFFF_FFFF`; a 32-bit (WOW64) process's addresses stay below `0xFFFF_FFFF`. The same numeric address
means different things in different processes. That is why another process's memory is reached through an
OS call (`ReadProcessMemory`), not through a pointer.

### Process handles and access rights
`OpenProcess(rights, …, pid)` returns a handle. Windows checks the requested rights against the target's
security descriptor and integrity level. This module asks for only:

| Right | Needed by |
|-------|-----------|
| `PROCESS_VM_READ` | `ReadProcessMemory` |
| `PROCESS_QUERY_INFORMATION` | `VirtualQueryEx`, Toolhelp module enumeration, `IsWow64Process2`, `GetProcessTimes` |

`PROCESS_VM_WRITE`, `PROCESS_VM_OPERATION` and `PROCESS_CREATE_THREAD` are never requested.

**Access denied** (`ERROR_ACCESS_DENIED`) has two common causes:
1. **The target runs elevated** (as administrator) and you don't. A medium-integrity process cannot open a
   high-integrity one. The transparent fix is to run this application as administrator too.
2. **The target is protected** (Protected Process Light, or an anti-cheat driver that strips handle rights).
   Read access is then unavailable by design. The application reports `AccessDenied` and does not try
   to get around it.

### Regions (`VirtualQueryEx`)
Memory is managed in pages (4 KiB), and pages with the same state and protection are reported as one region:

- **State**: only `MEM_COMMIT` regions contain data.
- **Type**: `MEM_IMAGE` (code and static data of an EXE/DLL), `MEM_PRIVATE` (heap, stacks: where most
  game objects live), `MEM_MAPPED` (file mappings).
- **Protection**: `PAGE_READWRITE`, `PAGE_EXECUTE_READ`, …, plus `PAGE_GUARD` (touching it raises an exception;
  the scanner skips it) and `PAGE_NOACCESS`.

Live game values (HP, coordinates) are in **writable** memory, which is why scans default to `WritableOnly`.

### Modules (Toolhelp32)
`CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32)` lists the loaded EXE/DLLs with their
base addresses. **ASLR** loads modules at a different base on every start, so an absolute address such as
`0x7FF602FD1234` is useless after a restart. `Game.exe+0x1234` stays valid until the game is updated.

> Just after a process starts, the loader may not have finished. Toolhelp then fails with
> `ERROR_PARTIAL_COPY` or returns a partial list. The module cache refreshes itself on a miss.

### Reading (`ReadProcessMemory`)
Copies bytes from the target into a local buffer. A read that crosses into an unmapped page fails with
`ERROR_PARTIAL_COPY`. The scanner therefore never reads across a region boundary, and reads each region in
1 MiB chunks: one system call per chunk, not one per value.

### 32-bit vs 64-bit targets
`IsWow64Process2` tells whether the target runs under WOW64 (32-bit). This changes the **pointer size** (4 vs 8
bytes), which every pointer read and every pointer-path hop depends on. The inspector itself runs 64-bit and can
read both.

---

## 2. Pointer paths

Game objects are allocated on the heap, so their addresses change every time the game runs. What stays stable
is a **chain of pointers starting from static data inside a module**:

```
Game.exe+0x1A2B3C, 0x10, 0x4
```

Resolution:

```
a0 = base(Game.exe) + 0x1A2B3C     static slot inside the module image
a1 = ReadPointer(a0) + 0x10        e.g. pointer to the "world" object, + offset of the player pointer
a2 = ReadPointer(a1) + 0x4         pointer to the player object, + offset of the HP field
HP = ReadInt32(a2)
```

`memlab> path Game.exe+1A2B3C,10,4` prints every hop. That's the fastest way to see where a chain breaks
(a null pointer usually means "not in game yet" or "wrong offset").

---

## 3. Workflow: find a value, then make it stable

Run MemoryLab (`tools/LineageClassicHunter.MemoryLab`, executable `memlab.exe`), ideally from an elevated prompt
if the game runs elevated.

### Step 1: Find the address (value scanning)
```
memlab> attach Game.exe
memlab> scan i32 850            # current HP shown in the game
memlab> next eq 790             # take damage, then filter by the new value
memlab> next unchanged          # stand still: drop values that changed for other reasons
memlab> results
```
If the value is unknown or displayed differently (e.g. a percentage), use relative filters instead:
`next dec`, `next inc`, `next changed`, `next unchanged`. Try `f32` if integer scans find nothing.

### Step 2: Understand the structure (snap/diff)
```
memlab> dump 1F2A3B4C5D0 128     # the HP address minus a bit: look at its neighbours
memlab> snap 1F2A3B4C000 512     # start of the suspected player structure
   ... move, take damage, change target in the game ...
memlab> diff                     # which offsets changed, shown as int32 and float
```
Fields that change together (X/Y coordinates, HP/MP) reveal the layout: offset `+0x24` = HP, `+0x40` = X, …

### Step 3: Find a stable path (pointer scanning)
```
memlab> pointers 1F2A3B4C024 400 static
Game.exe+0x1A2B3C   -> 0x1F2A3B4C000 + 0x24
```
A **static** result is a module-relative slot that points at the structure: that is your chain base.
If nothing static is found, take a heap result and run `pointers` on *its* address (multi-level chain).
Each level adds one offset to the path.

### Step 4: Verify across restarts
Restart the game, then `path Game.exe+1A2B3C,24` again. A correct path resolves to the new HP address.

### Step 5: Survive game updates (signatures)
After a patch, module offsets shift. Code that *uses* the static slot usually stays similar. Find a byte pattern
around that code (`pattern 48 8B 05 ?? ?? ?? ?? 48 85 C0 @Game.exe`) and recompute the offset from the match.

### Step 6: Configure the field
In `src/LineageClassicHunter.App/appsettings.json`:
```json
"MemoryInspection": {
  "Fields": [
    { "Name": "Player.Hp",    "Path": "Game.exe+1A2B3C,24", "Type": "Int32", "Min": 0, "Max": 100000 },
    { "Name": "Player.X",     "Path": "Game.exe+1A2B3C,40", "Type": "Float" },
    { "Name": "Player.Name",  "Path": "Game.exe+1A2B3C,80", "Type": "Utf16String", "Length": 16 }
  ]
}
```
Min/Max act as a **sanity check**: when a game update breaks a path, values become garbage, the field turns
`OutOfRange`, and the dashboard shows fewer valid fields.

### Step 7: Monster lists (collections)

Games keep objects such as monsters in a **table**: usually an array of pointers to object structures (sometimes
the structures themselves, back to back), plus an element count nearby.

1. Find one monster's structure with steps 1–3 (scan its HP, then `pointers` on that address). The pointer you
   find often sits inside the table.
2. Walk the suspected table and compare the elements:
   ```
   memlab> array 1F2A0001000 20 ptr 8       # 20 entries, pointer table, stride 8, show 8 int/float slots each
   ```
   Columns that look like coordinates (floats near the player's X/Y) and IDs (distinct integers) reveal the offsets.
3. Find the count: `scan i32 <number of monsters nearby>`, then `next` as monsters appear and disappear.
4. Configure the collection. With the name **`Monsters`** and the field names below, it feeds the game state:
   ```json
   "Collections": [
     {
       "Name": "Monsters",
       "Layout": "PointerArray",
       "BasePath": "Game.exe+1A2B3C, 10, 0",
       "CountPath": "Game.exe+1A2B3C, 18",
       "CountType": "Int32",
       "MaxCount": 256,
       "Fields": [
         { "Name": "Id",   "Offset": "0",  "Type": "UInt32" },
         { "Name": "X",    "Offset": "10", "Type": "Float" },
         { "Name": "Y",    "Offset": "14", "Type": "Float" },
         { "Name": "Hp",   "Offset": "20", "Type": "Int32", "Min": 0 },
         { "Name": "MaxHp","Offset": "24", "Type": "Int32", "Min": 1 },
         { "Name": "Name", "Offset": "30", "Type": "Utf16String", "Length": 16 }
       ]
     }
   ]
   ```
   `BasePath` points at the **first table entry** (note the trailing `, 0`: follow the pointer to the table, offset 0).
   Offsets are hexadecimal. The table is read in one call and each structure in one call. Null entries (free slots)
   are skipped, counts above `MaxCount` are truncated, and unreadable elements are counted rather than failing the whole list.

   Monster field names understood by the game state: `Id` (optional; the element address is used otherwise),
   `X`, `Y` (required), `Name`, `MapId`, `Hp` + `MaxHp` or `HpPercent`.

Field **names** matter: names from the game-state convention (`Player.Hp`, `Player.MaxHp`, `Player.Mp`,
`Player.MaxMp`, `Player.Level`, `Player.Name`, `Player.X`, `Player.Y`, `Player.MapId`) are picked up by the Game State
Provider (Phase 4) and become part of the validated game state. Any other name is kept for analysis only.

### Checking offsets against the screen

Offsets break with game updates, and a broken offset does not always produce an *invalid* value: it can read a
plausible but wrong number. If you configure the HP bar for the screen analysis (`ScreenAnalysis:Bars`, see the README),
the Game State Provider compares memory's HP ratio with the bar on every refresh (visual verification). A lasting
disagreement shows as a *mismatch* (amber game-state dot, a warning, an activity entry and a diagnostics hint) while the
memory values keep being used, which tells you exactly which field to re-scan.

---

## 4. How the module fits the architecture

```
IProcessMonitor (Phase 2) ── selected game process (ID + start time)
        │
        ▼
MemoryInspector ── opens IProcessMemory via IProcessMemoryProvider (once per process instance)
        │           closes it on exit / restart / ID reuse; retries a denied open only every 5 s
        ▼
IMemoryDataReader ── per field: Resolve(PointerPath) → Read → Decode → Validate(Min/Max)
        │
        ▼
MemoryInspectionSnapshot ── Changed event ──► Dashboard "Memory" row; read by the Game State Provider's memory provider
```

| Type | Role |
|------|------|
| `IProcessMemoryProvider` / `IProcessMemory` | Low-level read-only session: reads, regions, modules, pointer resolution |
| `IMemoryScanner` | Analytics: value scan / next scan, signatures, pointer discovery |
| `IMemoryDataReader` | Configured layout → validated `MemoryFieldReading`s |
| `IMemoryInspector` | Live, polled inspection of the selected game process |
| `MemoryInspectionModule` | Polls the inspector every `PollingIntervalMilliseconds` while the app runs |

The module depends only on Abstractions. It knows nothing about the Game State Provider, OpenCV, or the UI.
