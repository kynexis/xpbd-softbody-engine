# AGENTS.md — Space Survival

## Stack

- **Godot 4.7**, C# (`net8.0`), Forward Plus, 2D game
- Physics tick: 120 Hz, `max_physics_steps_per_frame=1` (see `project.godot`)
- Jolt is configured as the 3D engine but the game is 2D; creature soft-body physics is a **custom XPBD simulation**, not Godot physics bodies
- No test suite, CI, lint, or formatter config exists

## Build & run

- Godot builds the C# assembly automatically. Manual build: `dotnet build "Space Survival.csproj"` (note the **space** in the filename)
- Build output goes to `.godot/mono/temp/bin/Debug/` (gitignored); no `obj/` or `bin/` is created at the project root
- The project has a **single solution**: `Space Survival.sln` / `Space Survival.csproj` (with the space), matching `project.godot`'s `assembly_name="Space Survival"`. A Rider-generated duplicate (`SpaceSurvival.*`, no space) was removed before publishing.
- No `NuGet.config` is checked in — restore uses the default nuget.org feed. (The original development machine used a machine-local feed via a gitignored `NuGet.config`; remove any such local file before restoring.)
- No `godot` CLI on PATH; run the game through the Godot editor

## Entrypoints & flow

- **Main scene is `src/UI/MainMenu.tscn`** (not `Main.tscn`). Menu buttons switch scenes:
  - "LAUNCH GAME" → `res://Main.tscn` (root `SpaceWorld`)
  - "CREATURE EDITOR" → `res://src/CreatureEditor/CreatureEditor.tscn`
- **Autoload**: `CreatureDataBus` (`src/UI/CreatureDataBus.cs`) — blueprint save/load to `user://blueprints/*.json`, `DataToSpawn`/`DataToEdit` handoff dicts, exported `TuningData` resource

## Source layout

All code under `src/`, file-scoped namespaces `SpaceSurvival.<Domain>` in every file:

| Directory | Purpose |
|-----------|---------|
| `Core/`   | SoA data stores (`CellDataStore`, `SpringDataStore`, `ClusterDataStore`), `CellData`/`CellProperties`, `HexGrid`, `SpatialGrid`, `MemoryMarshalExtensions` |
| `Creatures/` | `Creature` (Node2D), `CreatureBuilder`, `CreatureSystemsManager`, `CreatureTuningData`, `EffectResolver`; `Physics/` subfolder: `CreaturePhysicsManager`, `CreatureForceManager`, `PhysicsSIMDKernels` |
| `CreatureEditor/` | Blueprint editor UI (`EditorRoot`, `DrawingCanvas`, `BlueprintController`) + `CreatureEditor.tscn` |
| `UI/`     | `CreatureDataBus` (autoload), `MainMenu` |
| `World/`  | `SpaceWorld`, `WorldGridManager` (hex grid), `WorldGridData`, `WorldSDFData` (SDF wall collision) |

## Physics architecture (non-obvious)

- `CreaturePhysicsManager` (a Node) owns the **global SoA stores** — flat pooled arrays holding ALL cells/springs of ALL creatures. A `Creature` holds only index lists (`CellIndices`, `SpringIndices`) into those shared stores. Do not add per-creature arrays for hot physics data.
- Simulation runs **4 substeps per frame** inside `CreaturePhysicsManager` (`substeps = 4`); slower systems (health/temperature/voltage) run at frame rate. Hot/warm/cold array tiers are marked in `CellDataStore`.
- `PhysicsSIMDKernels.cs` uses .NET 8 intrinsics (`System.Numerics.Vector<T>`) — keep hot loops in SoA layout and branch-free where possible
- Creature rendering uses `MultiMeshInstance2D` with direct GPU buffer writes (`_multimeshBuffer`) and a custom circle shader; debug `_Draw` overlays are gated behind `[Export]` bool toggles

## Repo conventions

- Assets (`.png`, `.jpg`, `.svg`, `.wav`, `.ogg`, `.mp3`) are tracked with **git-lfs**
- `Docs/` is gitignored — local dev notes only (roadmap, SIMD perf notes); don't treat it as canonical
- `.godot/` is generated — never commit changes there
