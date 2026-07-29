# AGENTS.md — Space Survival

## Stack

- **Godot 4.7**, C# (`net8.0`), Forward Plus renderer, Jolt Physics
- Single project: `SpaceSurvival.csproj` / `SpaceSurvival.sln`
- Assembly name: `Space Survival`
- NuGet uses a local feed at `/home/founder/nuget-local` (plus nuget.org fallback)

## Source layout

All code lives under `src/`, organized by domain:

| Directory | Purpose |
|-----------|---------|
| `Core/`   | Shared data types: `GridTile`, `ShipGridData`, `ShipSDFData` |
| `Editor/` | Creature/ship blueprint editor tools |
| `Grid/`   | `ShipGridManager` — ship tile grid logic |
| `Physics/`| XPBD soft-body creature simulation (`Creature`, `PhysicsCell`, `PhysicsSpring`, etc.) |
| `Player/` | `PlayerController`, inventory, mining laser |
| `Ship/`   | `ShipController` |
| `UI/`     | `CreatureDataBus` (autoload), `MainMenu` |
| `World/`  | `SpaceWorld`, `Asteroid` |

## Key wiring

- **Autoload**: `CreatureDataBus` is registered as a global singleton in `project.godot`. It handles blueprint save/load to `user://blueprints/*.json`.
- **Main scene**: `Main.tscn`
- **Namespace convention**: files under `src/` use `SpaceSurvival.<Domain>` namespaces (e.g. `SpaceSurvival.Physics`, `SpaceSurvival.Player`). Some files omit namespaces — check before adding `using` directives.

## Development

- No test suite, CI, or lint step exists.
- Run the game via Godot editor or `godot` CLI from the project root.
- The Godot editor builds C# assemblies automatically. For manual builds: `dotnet build "SpaceSurvival.csproj"`.
- `.godot/` and `bin/` are generated — never commit changes there (both are gitignored).

## Physics system

The creature soft-body system is the core simulation. Key classes:
- `Creature` — top-level Node2D owning cells and springs
- `PhysicsCell` — individual cell with position, velocity, type
- `PhysicsSpring` — spring constraint between two cells
- `CreatureForceManager` / `CreatureSystemsManager` — force application and subsystems
- `CellProperties` — static lookup table per cell type
- `CreatureTuningData` — exported Resource for editor tuning

Rendering uses `MultiMeshInstance2D` for GPU-accelerated cell drawing. Debug overlays (`_Draw`) are gated behind `[Export]` bool toggles.

## Git

- `.gitattributes` configures LFS for assets (`.png`, `.jpg`, `.svg`, `.wav`, `.ogg`, `.mp3`)
- `Docs/` directory is gitignored (local dev notes)
