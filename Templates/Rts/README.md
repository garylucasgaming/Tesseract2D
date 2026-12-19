# Rts Template

Top-down RTS skirmish vertical slice: worker/soldier/archer units, selection and orders, building placement, production queues, crystal resources, scripted enemy waves, minimap, and fog masking. Prefab-heavy showcase (11 prefabs) with a wave director. See [docs/templates/32-rts-template.md](../../docs/templates/32-rts-template.md) and [docs/35-template-professionalization-plan.md](../../docs/35-template-professionalization-plan.md) §6.6.

## Launch and build

Prerequisites: .NET SDK 8 (repo-root `global.json` pins `8.0.428`, `rollForward: latestFeature`).

- Build engine + this template: `./scripts/build.ps1` from the repo root (Rts's Gameplay csproj is in its build list).
- Package and run a standalone desktop build: start the Photino/React editor (`dotnet run --project Engine.Frontend/Engine.Frontend.csproj`), open this folder as the project, and run the Build tool's `build.run { target: "desktopgl" }`.
- Dev run: `dotnet run --project Source/Rts.Desktop -- --project <path to this folder>`. The host walks up to `Content/ProjectManifest.db`, loads built content from `Content/Bin/Content`, and force-loads `Rts.Gameplay` (`Source/Rts.Desktop/Program.cs`).
- `Content/Bin` is gitignored; regenerate it with the editor's content build. Gameplay scripts are `Content/Assets/Scripts/*.cs`, compiled into `Rts.Gameplay`.

The manifest boots 1280×720 DesktopGL with startup scene `Content/Assets/Scenes/Skirmish.scene`.

## Controls

From `Content/GameplayInput.inputactions`:

| Action | Keyboard / mouse | Gamepad |
|---|---|---|
| MoveX / MoveY (camera) | `WASD`, arrows | Left stick (Axis0/Axis1), D-pad |
| Select | Mouse left | A |
| Command | Mouse right | B |
| Stop | `S` | X |
| Cancel | `Escape` | Back |
| ToggleFlow / ToggleDebug | `F1` / `F2` | Y / — (keyboard only) |
| ZoomIn / ZoomOut | `E` / `Q` | Right / left trigger |
| BuildHotkey | `B` | — (keyboard only) |
| TrainWorker / TrainSoldier / TrainArcher | `1` (+Numpad) / `2` (+Numpad) / `3` (+Numpad) | — (keyboard only) |
| Restart | `R` | Start |

## Architecture

- **Scene:** one `Skirmish.scene`; actors spawn from prefabs and databases.
- **Scripts (14):** `SelectionManager` + `OrderProcessor` (click selection/orders), `UnitController`, `BuildPlacer` (building placement), `Producer` (production queues), `CrystalNode` (resources), `WaveDirector` (scripted waves), `CameraRig` + `MinimapController` (camera/minimap), `FogMaskFeed` + `RtsOverlaySystem` (fog/overlays), `RtsHud`, `RtsDataComponents`, `RtsRuntimeUtil`.
- **Prefabs:** `Worker`, `Soldier`, `Archer`, `Raider`, `Brute`, `Barracks`, `BarracksSite`, `CommandCenter`, `Camp`, `CrystalNode`, `CrystalNodeRich`.
- **Data:** `Databases/` — `Units`, `Buildings`, `Resources`, `TerrainTiles`, `Waves`.
- **Effects:** `crystal_pulse.fx`, `fog_of_war.fx`, `water_sparkle.fx`.

## Adding content

1. Add a unit or building row in `Databases/Units.database`/`Buildings.database` (unique, nonempty `AssetID`), then author a matching `.prefab` in `Content/Assets/Prefabs/` (copy `Soldier.prefab` as a starting point).
2. Add a wave to `Databases/Waves.database` for the `WaveDirector` to spawn.
3. Rebuild `Content/Bin` and the `Rts.Gameplay` project.

## Performance and scaling

Unit avoidance is intentionally kept O(n²) at the current scale; plan §6.6 says add a spatial hash only when unit-count targets require it. The minimap and per-frame selection scans are the other watch points (`MinimapController.cs`, `SelectionManager.cs`). No per-template profiling numbers exist yet — plan §11 defines the intended before/after verification.

## Known limitations

- Plan §6.6 open items: no footprint occupancy/ tile restoration on destruction/depletion, missing prefab/destination validation before committing resources (`BuildPlacer.cs`, `Producer.cs`), minimap marker cap and stale terrain, `S` camera/Stop conflict, `Q`/`E` zoom not edge-triggered, raw mouse-button orders instead of action-map routing, `PlaySfx` not honoring `volumeScale` (`RtsRuntimeUtil.cs`), and static match state.
- Engine-level: packaged play-mode scenes with ≥1 enabled light can render black after the lighting pass's batch break (`docs/10-known-issues.md`, Lighting).

## Assets and licenses

All template assets are CC0; see [CREDITS.md](CREDITS.md) for the per-asset table and [Licenses/](Licenses/) for bundled license files (KayKit packs for the pre-rendered unit/building/tile sprites, Kenney Pixel UI Pack, Input Prompts, Kenney Fonts, plus template-derived/synthesized assets).
