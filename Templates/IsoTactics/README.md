# IsoTactics Template

Isometric turn-based tactics vertical slice: one map, grid movement with a cursor, turn-based actions (move/attack/wait), attack-range overlays, fog of war, and a tactical HUD. See [docs/templates/27-isometric-tactical-template.md](../../docs/templates/27-isometric-tactical-template.md) and [docs/35-template-professionalization-plan.md](../../docs/35-template-professionalization-plan.md) §6.7.

## Launch and build

Prerequisites: .NET SDK 8 (repo-root `global.json` pins `8.0.428`, `rollForward: latestFeature`).

- Build engine + this template: `./scripts/build.ps1` from the repo root (IsoTactics' Gameplay csproj is in its build list).
- Package and run a standalone desktop build: start the Photino/React editor (`dotnet run --project Engine.Frontend/Engine.Frontend.csproj`), open this folder as the project, and run the Build tool's `build.run { target: "desktopgl" }`.
- Dev run: `dotnet run --project Source/IsoTactics.Desktop -- --project <path to this folder>`. The host walks up to `Content/ProjectManifest.db`, loads built content from `Content/Bin/Content`, and force-loads `IsoTactics.Gameplay` (`Source/IsoTactics.Desktop/Program.cs`).
- `Content/Bin` is gitignored; regenerate it with the editor's content build. Gameplay scripts are `Content/Assets/Scripts/*.cs`, compiled into `IsoTactics.Gameplay`.

The manifest boots 1280×720 DesktopGL with startup scene `Content/Assets/Scenes/SunderedBridge.scene`.

## Controls

From `Content/GameplayInput.inputactions`:

| Action | Keyboard | Gamepad |
|---|---|---|
| MoveX / MoveY (cursor) | `WASD`, arrows | Left stick (Axis0/Axis1), D-pad |
| Confirm | `Enter`, `Space` | A |
| Attack | `1`, `A` | X |
| Wait | `2`, `S` | B |
| Cancel | `Escape` | Back |
| Restart | `R` | Y |

## Architecture

- **Scene:** one `SunderedBridge.scene` — an isometric map authored from `Databases/TerrainTiles.database`.
- **Scripts (7):** `TurnSystem` (turn sequencing, action menus, range overlays — the largest system), `IsoGrid` (grid math/ranges), `TacticalUnit` + `UnitDataComponent` (unit rows), `FogOfWarSystem` (fog texture updates), `TacticalHud`, `IsoTacticsRuntime` (bridge/glue).
- **Data:** `Databases/Units.database` (unit rows — mistyped rows currently silently become Enemy units; plan §6.7) and `TerrainTiles.database`.
- **Effects:** `fog_of_war.fx`, `selection_pulse.fx`, `water_shimmer.fx`.

## Adding content

1. Add a unit row to `Databases/Units.database` (unique, nonempty `AssetID`) and place its actor in `SunderedBridge.scene` — `TacticalUnit` consumes the rows.
2. Extend the map via the editor tile tools using `TerrainTiles.database`.
3. Add a new action by extending `TurnSystem.cs` in `Content/Assets/Scripts/`, then rebuild `Content/Bin` and the `IsoTactics.Gameplay` project.

## Performance and scaling

Per-frame cost is dominated by fog texture updates and HUD/overlay redraws; plan §6.7 flags caching fog texture updates and HUD references as the scaling cleanup. The map is a single fixed bridge scenario, so scale expectations are qualitative only — no per-template profiling numbers exist yet (plan §11).

## Known limitations

- Plan §6.7 open items: movement/actions not yet routed through authored action maps (`TurnSystem.cs`), attack-range overlay ignoring minimum range (`TurnSystem.cs`, `IsoGrid.cs`), the advertised Back action missing in the initial action menu (`TacticalHud.cs`), mistyped unit rows silently creating Enemy units (`TacticalUnit.cs`), fog caching/disposal, and static turn-system bridge state.
- Engine-level: packaged play-mode scenes with ≥1 enabled light can render black after the lighting pass's batch break (`docs/10-known-issues.md`, Lighting).

## Assets and licenses

All template assets are CC0; see [CREDITS.md](CREDITS.md) for the per-asset table and [Licenses/](Licenses/) for bundled license files (Kenney Sketch Town, Kenney Fonts, plus template-generated/synthesized assets).
