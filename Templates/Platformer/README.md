# Platformer Template

Side-scrolling platformer vertical slice (three levels, coins, hazards, moving platforms, goal doors, and a completion screen). Ships a packaged editor workflow example: tile databases, a tile-atlas platformer, prefab physics props, and a small sprite-shader set. See [docs/templates/25-platformer-template.md](../../docs/templates/25-platformer-template.md) and [docs/35-template-professionalization-plan.md](../../docs/35-template-professionalization-plan.md) §6.2 for the professionalization queue.

## Launch and build

Prerequisites: .NET SDK 8 (the repo-root `global.json` pins `8.0.428`, `rollForward: latestFeature`).

- Build engine + this template: `./scripts/build.ps1` from the repo root (`Templates/Platformer/Source/Platformer.Gameplay/Platformer.Gameplay.csproj` is in its build list).
- Package and run a standalone desktop build: start the Photino/React editor (`dotnet run --project Engine.Frontend/Engine.Frontend.csproj`), open this folder as the project, and run the Build tool's `build.run { target: "desktopgl" }`; it recreates `Build/desktopgl` and publishes `Source/Platformer.Desktop` there.
- Dev run: `dotnet run --project Source/Platformer.Desktop -- --project <path to this folder>`. The host (`Engine.Desktop.Host`) walks up from that root to find `Content/ProjectManifest.db`, loads built content from `Content/Bin/Content`, and force-loads the `Platformer.Gameplay` assembly (`Source/Platformer.Desktop/Program.cs`).
- `Content/Bin` is gitignored; regenerate it with the editor's content build. Gameplay scripts are `Content/Assets/Scripts/*.cs`, compiled into `Platformer.Gameplay` via the csproj `<Compile Include>`.

The manifest boots 1280×720 DesktopGL with startup scene `Content/Assets/Scenes/Level1.scene`.

## Controls

From `Content/GameplayInput.inputactions` (persistent rebinds via `Engine/Runtime/InputManager.cs`):

| Action | Keyboard / mouse | Gamepad |
|---|---|---|
| Move | `A`/`D`, `←`/`→` | Left stick (Axis0), D-pad |
| Jump | `Space`, `W`, `↑` | A |
| Start | `Enter` | Start |

## Architecture

- **Scenes:** `Level1.scene`–`Level3.scene` (+ per-level tilemap YAML `Level*_MapL*.yaml`), connected by `LevelFlow.cs`.
- **Scripts:** `PlatformerPlayer` (movement/jump), `PlatformerInput` (reads the input map), `CoinPickup`, `DangerZone`, `GoalDoor`, `LevelFlow` (level transitions + win screen), `PlatformerAudio`, `PlatformerTriggerUtil`.
- **Data:** `Databases/PlatformerTiles.database` (tile definitions); `Prefabs/Crate.prefab` (physics prop); `AnimTrees/player.animtree`; sprite shaders in `Effects/` (`hero_aura.fx`, `shimmer.fx`, `torch_flicker.fx`, `water_wave.fx`).
- **Assets:** Kenney Pixel Platformer tiles/characters, UI panels, input prompts, Kenney Pixel font, synthesized SFX + music loop.

## Adding content

1. Add or edit a tile row in `Content/Assets/Databases/PlatformerTiles.database` (unique, nonempty `AssetID` per row).
2. Paint it into a level with the editor Tilemap tool, or extend `Level*_MapL*.yaml`.
3. Author a new trigger/pickup by copying a script such as `CoinPickup.cs` into `Content/Assets/Scripts/`, then place it in a scene and rebuild the content (`Content/Bin`) and the `Platformer.Gameplay` project.

## Performance and scaling

A small static level budget; the frame cost is dominated by tilemap rendering and Aether physics. Expect qualitative headroom at this scope — no per-template profiling numbers exist yet (see plan §11 for the intended before/after verification). Movement-platform rider carry is a known physics-layer gap (plan §6.2).

## Known limitations

- Tracked `Build/` output and `.scene.bak*` backups were removed from version control; rebuild via the editor's Build tool.
- Plan §6.2 open items: horizontal moving-platform rider carry in the physics/path-follower layer, a configurable level-transition delay, and keeping the final completion screen until explicit confirmation (`LevelFlow.cs`).
- Engine-level: packaged play-mode scenes with ≥1 enabled light can render black after the lighting pass's batch break (`docs/10-known-issues.md`, Lighting); `Content/Bin` path expectations are documented in the same doc under Content/Build.

## Assets and licenses

All template assets are CC0; see [CREDITS.md](CREDITS.md) for the per-asset table and [Licenses/](Licenses/) for the bundled license files (Kenney packs verified against their `License.txt` at import; synthesized audio dedicated to the public domain).
