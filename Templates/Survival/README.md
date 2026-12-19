# Survival Template

Top-down survival/crafting vertical slice: procedurally assembled world (day/night cycle), resource harvesting, inventory + crafting recipes, building placement, a tech tree, stat upgrades, enemy raids, and a large script-composed HUD. See [docs/templates/33-survival-template.md](../../docs/templates/33-survival-template.md) and [docs/35-template-professionalization-plan.md](../../docs/35-template-professionalization-plan.md) §6.4.

## Launch and build

Prerequisites: .NET SDK 8 (repo-root `global.json` pins `8.0.428`, `rollForward: latestFeature`).

- Build engine + this template: `./scripts/build.ps1` from the repo root (Survival's Gameplay csproj is in its build list).
- Package and run a standalone desktop build: start the Photino/React editor (`dotnet run --project Engine.Frontend/Engine.Frontend.csproj`), open this folder as the project, and run the Build tool's `build.run { target: "desktopgl" }`.
- Dev run: `dotnet run --project Source/Survival.Desktop -- --project <path to this folder>`. The host walks up to `Content/ProjectManifest.db`, loads built content from `Content/Bin/Content`, and force-loads `Survival.Gameplay` (`Source/Survival.Desktop/Program.cs`).
- `Content/Bin` is gitignored; regenerate it with the editor's content build. Gameplay scripts are `Content/Assets/Scripts/*.cs`, compiled into `Survival.Gameplay`.

The manifest boots 1280×720 DesktopGL with startup scene `Content/Assets/Scenes/World.scene`.

## Controls

From `Content/GameplayInput.inputactions` (largest template action set; every action has a unique gamepad binding — plan §6.4):

| Action | Keyboard | Gamepad |
|---|---|---|
| MoveX / MoveY | `WASD`, arrows | Left stick (Axis0/Axis1) |
| Interact | `E`, `Enter` | A |
| Attack | `J`, `Z` | X |
| Inventory | `I`, `Tab` | Back |
| Crafting / Craft | `V` / `C` | Right stick / Left shoulder |
| Tech / CycleTech / BuyTech | `T` / `U` / `G` | Right shoulder / Left stick / D-pad left |
| Stats / CycleStat / SpendStat | `K` / `L` / `H` | Left trigger / D-pad down / D-pad up |
| Build / Place | `B` / `F` | Right trigger / Y |
| ViewZUp / ViewZDown | `.` / `,` | keyboard only |
| CycleRecipe | `R` | Start |
| Cancel | `Escape` | B |

## Architecture

- **Scene:** one `World.scene`; `WorldGen.cs` assembles the world, `DayNightCycle.cs` drives time-of-day.
- **Scripts (27):** harvesting (`Harvester`, `ResourceNodeComponent`), inventory/crafting (`InventoryController`, `Crafter`, recipe buttons), building (`BuildPlacer`, `BuildingData/InstanceComponent`, `BuildButtonComponent`), progression (`TechController`, `StatsController`, stat/tech data), threats (`EnemyBrain`, `RaidDirector`), HUD (`SurvivalHud`), plus `ClickMoveController`, `ZLevel*` (depth sorting), `SurvivalRuntimeUtil`, `SurvivalWorldSource`.
- **Data:** `Databases/` — `Items`, `Recipes`, `Buildings`, `Resources`, `Enemies`, `Stats`, `Tech`, `TerrainTiles` (no prefabs; actors are script/scene-authored).

## Gameplay rules

- **Death & respawn (deterministic):** at 0 HP the player respawns at the
  world's spawn cell on the surface layer with full health. The penalty is
  half of the XP accumulated toward the current level; levels, stat/tech
  points and inventory are kept (`StatsController.TakeDamage`).
- **Raid building damage:** night raiders target the player as usual; when
  the player is unreachable on the raider's layer (another layer, or pathing
  failed) they attack the nearest placed building on their layer instead
  (`EnemyBrain.TryAttackOrTargetNearestBuilding`). Buildings are destructible,
  not repairable: at 0 HP the footprint reverts to the original terrain tiles
  and materials are not refunded; buildings can be rebuilt.
- **Purchased MoveSpeed** is an absolute px/s value consumed directly by
  `ClickMoveController` movement.

## Adding content

1. Add a row to the relevant database — e.g. a recipe in `Databases/Recipes.database` or an item in `Databases/Items.database` (unique, nonempty `AssetID`); crafting/tech UI reads these rows.
2. Add a new resource node or enemy behavior by copying a script such as `Harvester.cs`/`EnemyBrain.cs` into `Content/Assets/Scripts/` and placing it in `World.scene`.
3. Rebuild `Content/Bin` and the `Survival.Gameplay` project.

## Performance and scaling

The world scene is the largest of the seven templates; plan §6.4 flags closed-panel HUD scanning (`SurvivalHud.cs`) as the main per-frame scan to reduce. Expect qualitative scaling pressure with world size and HUD panel count; no per-template profiling numbers exist yet (plan §11).

## Known limitations

- Closed-panel HUD scanning was reduced (cached controller refs, per-panel
  early-out); qualitative scaling pressure with world size and HUD panel
  count remains — no per-template profiling numbers exist yet (plan §11).
- Inventory/tech panel UI redesign is deferred until shared engine input
  focus lands (plan §6.4).
- No hunger/eating, item durability or stack-size systems: `Food` items are
  craftable goods only, and tools/weapons never wear out (removed inert
  `FoodValue`/`Durability`/`MaxStack` fields — plan §6.4 scope-honesty).
- StorageCrate (a building with no storage behavior) and the Character tech
  branch (Vitality/Swiftness/GatheringPro/Warrior, which had no implemented
  modifiers) were removed; `Fortification` is now a Building-branch endpoint.
- Engine-level: packaged play-mode scenes with ≥1 enabled light can render black after the lighting pass's batch break (`docs/10-known-issues.md`, Lighting).

## Assets and licenses

All template assets are CC0; see [CREDITS.md](CREDITS.md) for the per-asset table and [Licenses/](Licenses/) for bundled license files (KayKit baked world art, Kenney Micro Roguelike/Pixel UI Pack/Fonts, audio packs, plus template-derived/synthesized assets; the superseded Kenney Tiny Town/Tiny Dungeon terrain art records are retained as historical provenance).
