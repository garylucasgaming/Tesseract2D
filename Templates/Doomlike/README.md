# Doomlike Template

First-person raycast (Wolfenstein/Doom-style) shooter vertical slice: one level with enemies, projectiles, pickups, an exit, and a HUD. Renders via the engine's raycast rendering path; no 3D scene graph. See [docs/templates/29-doomlike-raycast-template.md](../../docs/templates/29-doomlike-raycast-template.md) and [docs/35-template-professionalization-plan.md](../../docs/35-template-professionalization-plan.md) §6.3.

## Launch and build

Prerequisites: .NET SDK 8 (repo-root `global.json` pins `8.0.428`, `rollForward: latestFeature`).

- Build engine + this template: `./scripts/build.ps1` from the repo root (Doomlike's Gameplay csproj is in its build list).
- Package and run a standalone desktop build: start the Photino/React editor (`dotnet run --project Engine.Frontend/Engine.Frontend.csproj`), open this folder as the project, and run the Build tool's `build.run { target: "desktopgl" }`.
- Dev run: `dotnet run --project Source/Doomlike.Desktop -- --project <path to this folder>`. The host walks up to `Content/ProjectManifest.db`, loads built content from `Content/Bin/Content`, and force-loads `Doomlike.Gameplay` (`Source/Doomlike.Desktop/Program.cs`).
- `Content/Bin` is gitignored; regenerate it with the editor's content build. Gameplay scripts are `Content/Assets/Scripts/*.cs`, compiled into `Doomlike.Gameplay`.

The manifest boots 1280×720 DesktopGL with startup scene `Content/Assets/Scenes/Level1.scene`.

## Controls

From `Content/GameplayInput.inputactions` (mouse-look via the raycast renderer; gamepad twin-stick style):

| Action | Keyboard / mouse | Gamepad |
|---|---|---|
| MoveForward | `W`, `S` (reversed) | Left stick Y (Axis1), D-pad |
| Strafe | `D`, `A` (reversed) | Left stick X (Axis0), D-pad |
| Turn | `←`/`→` | Right stick X (Axis2) |
| Fire | Mouse left, `Space`, `F` | X |
| Interact | `E`, `Enter` | A |
| Restart | `R` | Back |

## Architecture

- **Scene:** a single `Level1.scene` — walls/tiles from `Databases/DoomTiles.database` drive the raycast renderer.
- **Scripts:** `DoomPlayer` (movement, health, weapon), `DoomProjectile`, `DoomEnemy` (pursuit/pathing), `DoomPickup`, `DoomExit` (level completion), `DoomHud` (status + prompts), `DoomRuntimeUtil` (shared helpers, pathfinding fallback).
- **No prefabs/animtrees:** enemies and props are authored directly in the scene; UI is script-composed.

## Adding content

1. Extend the level by painting walls/entities into `Level1.scene` with the editor tile tools using `DoomTiles.database` rows (unique, nonempty `AssetID`).
2. Add an enemy or pickup variant by copying `DoomEnemy.cs`/`DoomPickup.cs` into `Content/Assets/Scripts/` and placing the new component in the scene.
3. Rebuild `Content/Bin` and the `Doomlike.Gameplay` project.

## Performance and scaling

Raycast rendering is column-bound (viewport width), and the enemy count drives pathfinding cost: plan §6.3 flags the per-enemy per-frame BFS fallback (`DoomRuntimeUtil.cs`) as the known hot spot to replace with the engine's `PathfinderComponent`/`NavigationGrid` plus request budgeting. Keep enemy counts qualitative-modest until that lands; no per-template profiling numbers exist yet (plan §11).

## Known limitations

- Plan §6.3 open items: BFS fallback pathing, hardcoded `[E]`-style keyboard prompts instead of prompts generated from active bindings, global (non-spatial) audio entities, missing sensitivity/FOV/audio settings, no focus-loss/menu behavior, and uncached hot entity/enemy/projectile lookups.
- Engine-level: packaged play-mode scenes with ≥1 enabled light can render black after the lighting pass's batch break (`docs/10-known-issues.md`, Lighting).

## Assets and licenses

All template assets are CC0; see [CREDITS.md](CREDITS.md) for the per-asset table and [Licenses/](Licenses/) for bundled license files (Kenney Tiny Dungeon, Kenney Fonts, plus template-derived/synthesized assets).
