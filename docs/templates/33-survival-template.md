# 33 — Survival Template Plan

Status: **Implemented (2026-12-16)**. Ships as `Templates/Survival/` (project + `Survival.Gameplay` + `Survival.Desktop`), per the packaging rules in [25-platformer-template.md](25-platformer-template.md) §1 and the project layout proven by [26-topdown-rpg-template.md](26-topdown-rpg-template.md). Universal code goes to `Engine/ECS` / `Engine/Gameplay`, never into the template. **The procedural multi-z world is the centerpiece — see §5.** Pathfinding showcase lives in [32-rts-template.md](32-rts-template.md); this template *reuses* the A* stack and adds the multi-z navigation gap (§4).

## 1. Purpose

- **Showcase:** noise-graph procedural world generation - a **3D `.noise` field sampled per (x, y, z)** across eight logical layers rendered through **five stacked display tilemaps** (current viewed z slice plus the four below it), database-driven resources/tools/tiers/recipes/tech, base building with dynamic nav-grid rebuilds, crafting progression, leveling (XP -> tech points for unlocks + stat points for the character), natural z-level fauna plus periodic night raids, and day/night lighting.
- **Baseline:** starting point for 2D survival games (Ark/Palworld-style loop: gather → craft tiers → build → survive raids).
- **Learning path:** the flagship worldgen demo — a `.noise` graph becomes a playable layered world, with the engine's original "z-level slices through layered tilemaps" vision ([archive/15-beta-todo.md](../archive/15-beta-todo.md)) as the shipped result.

## 2. Scope — vertical slice

- **One scene, five stacked display tilemaps over eight logical layers** (64x48 cells, 16px): display slots 0..4 show `ViewZ`, `ViewZ-1`, ..., `ViewZ-4` with per-slot origin offset/tint/opacity; logical layers z0..2 Magma Depths, z3..6 Caverns, z7 Surface (see section 11 implementation notes).
- **Procedural fill at new-world start:** a `WorldGen` script samples the bound 3D noise per cell for all eight logical layers into a `SurvivalWorldSource` (`ITileMapSource` seam); the five display maps render slices of that source without repainting tilemaps. Resource nodes spawn as entities per layer. Regenerable from a seed.
- **Z-view + travel:** pressing `,`/`.` moves the viewed slice stack up/down (view/camera only - never moves the player). Player movement is point-and-click layered A* (`ClickMoveController` over `LayeredNavigationGrid`); crossing z levels requires walking through slope cells flagged `TileDataComponent.IsSlope` during worldgen.
- **Gathering:** nodes have HP, a required tool tier and yields (database rows): Trees (wood), Stone outcrops, Fiber bushes, Berry bushes (food), Copper/Iron veins (deeper = richer), Mushrooms (cave food). Node HP/tool-tier gating makes tools matter; nodes deplete and can respawn on a timer.
- **Crafting & tool tiers:** Wood → Stone → Copper → Iron axes/picks/swords. Recipes need a station (none / Workbench / Furnace: ore → ingots) and, once unlocked, list ingredients → product. Tier gates harvest yield and damage — the classic survival treadmill, all rows in databases.
- **Base building:** placement ghost snapped to the grid, validity check, then the footprint is painted as collider tiles on completion — walls actually block pathing and raids must route around them (reuses the doc 32 §5-Tier2 living-grid story). Buildings: Wall, Workbench, Furnace, Campfire (cooking + light), Torch.
- **Enemies:** natural fauna per z — `CaveCrawler` (roams Caverns), `DeepStalker` (Magma Depths, tough, rare loot) — plus **night raids**: at nightfall a `RaidPack` spawns at the surface map edge and A*-chases the player's camp/buildings. Combat: melee with equipped sword tier; enemies drop loot + XP.
- **Progression:** XP from harvest/craft/kills → level-up grants **+1 tech point** and **+2 stat points**. Stats: MaxHealth, MoveSpeed, GatherYield, DamageMult (allocated in a Stats panel). `Tech.database` rows define unlockable craft recipes/buildings with tech-point costs and prerequisites — the tech tree is pure data + one UI panel.
- **UI:** HUD (health/XP/level, tech + stat point badges, day-night clock), inventory panel (List + drag/drop), crafting panel at stations, tech tree panel, stats panel, build radial/card, control legend. No minimap (doc 32 ships that recipe).
- **Out of slice:** save system (recorded as future work — note procedural worlds make persistence *more* interesting later), taming/companions, farming, weather, bosses, multiplayer (scope rule — none).

## 3. What already exists (verified against source)

| Capability | Anchor |
|---|---|
| **3D noise sampling for z-level slices** — `NoiseComponent.Sample01(x, y, z)`, pure-data component + sampler helper | `Engine/ECS/Components/NoiseComponent.cs:19-78` (3D overload `:75`) |
| `NoiseGraphSampler.Sample01(x, y[, z])` per-sample graph evaluation | `Engine/Runtime/NoiseGraphSampler.cs:45,91-94`; primitives `Engine/Noise/NoiseSampler.cs:189,200` |
| Noise graph node vocabulary: `noise.perlin/simplex/value/worley/white/fbm/warp/remap/invert/falloff/curve` + fbm variants `ridged`/`pingpong` | `Engine/Runtime/NoiseNodeEvaluators.cs:50-70,407-411` |
| Noise authoring tools (`noise.list/get/open/save/validate/preview`) + built-in noise-editor tool | `Editor.Backend/Graphs/NoiseCommands.cs:35-93`; tool list in [../08-react-editor-boundary.md](../08-react-editor-boundary.md) `:46` |
| **Multi-map scenes:** `SceneMaps` + `ActiveMapIndex` | `Engine/ECS/GameScene.cs:62-72` |
| Per-map visibility persisted (`VisibleMaps` → `map.IsEnabled`) and the tile renderer skips disabled maps | `Engine/Serialization/SceneSerializer.cs:40,149,391-403`; `Engine/Gameplay/TileMapRenderSystem.cs:245` |
| Colliders generated across **all** `SceneMaps` | `Engine/Gameplay/TileMapColliderSystem.cs:98-100` |
| A* + `PathfinderComponent` (MoveSpeed, StoppingDistance, PathSmoothing) | `Engine/Gameplay/Pathfinding/AStarPathfinder.cs:55`; `Engine/ECS/Components/PathfinderComponent.cs:60` |
| Living nav grid: `Map.SetTileData` → `Map.Version` bump → `NavigationGrid` auto-rebuild | `Engine/Gameplay/Map.cs:719,635`; `Engine/ECS/Systems/PathfindingSystemBase.cs:89-103` |
| Tile read/write + cell↔world math | `Engine/Gameplay/Map.cs:694-738`; `Engine/Gameplay/MapGridMath.cs:90,112` |
| Tile `hasCollider` + free-form `Tags` | `Engine/ECS/Components/TileDataComponent.cs:41,49` |
| Databases at runtime (`scene.Database`, name/id lookup, runtime row edits) | `Engine/Runtime/DatabaseManager.cs:13-168`; `Engine/Collections/Database.cs:49-63` |
| Inventory UI parts: `ListBoxComponent`/`ListBoxItemComponent`, `UIDragDropComponent`/`UIDropTargetComponent`, Screen/World canvases | `Engine/ECS/Components/UI/` |
| Lighting (day/night ambient lerp + torch/campfire points) | `Engine/ECS/Systems/LightingSystem.cs`; `AmbientLight2D`/`PointLight2D` |
| Shaders: per-entity `ShaderComponent` + typed params + built-in `Time` uniform; ShaderGraph authoring via `juicefx.save` | `Engine/ECS/Components/ShaderComponent.cs:25-66`; `Engine/ECS/Systems/ShaderParameterBinder.cs:105`; recipe in [25-platformer-template.md](25-platformer-template.md) §4 |
| Mouse picking (`Input.MousePosition` + `Camera2D.ScreenToWorld`), camera zoom + map limits | `Engine/Runtime/Input.cs:99`; `Engine/Utilities/Camera2D.cs:45`; `Engine/ECS/Components/GameCameraComponent.cs:44,95-139` |
| Runtime spawning/prefab instantiation; GameEvent dispatch; positional audio; headless `RunFrames` | `Engine/ECS/GameScene.cs:296-355`; `Engine/Runtime/PrefabRuntime.cs:78`; `Engine/Runtime/GameEvent.cs:63-80`; `Engine/ECS/Components/AudioComponent.cs:94-116`; `Engine/Runtime/GameHost.cs:766` |

**Surveyed and absent** in `Engine/`: multi-z pathfinding (the one real gap, §4), inventory/tech/stat systems, hunger/thirst, day-night cycle — all survival logic is template-composed from the parts above.

## 4. Engine gaps & proposed additions

| Addition | Home | Notes |
|---|---|---|
| **Multi-z pathfinding (per-level)** — the slice's engine lift | `Engine/ECS/Systems/PathfindingSystemBase.cs` + `PathfinderComponent` | Today the grid snapshots only `scene.ActiveMap` and agents off it fail (`PathfindingSystemBase.cs:73-85,170`; `NavigationGrid` is already per-`Map` — `NavigationGrid.cs:34`). Add a per-map grid cache (map → `NavigationGrid`, each invalidated on *that* map's `Version`) and `PathfinderComponent.NavMapName` (empty = ActiveMap, fully backward compatible). Agent cell math resolves against its target map. This gets agents pathing on **any single level** — deliberately *not* a cross-level pathfinder (see next row). Tests: two-map scene where an agent paths on a **non-active** map; a `SetTileData` on that map rebuilds only its grid. |
| **Cross-z pathfinding** — decomposed, template-local; no 3D pathfinder in the slice | template-local (`ZLevelController` order queue) | True multi-level A* is out of slice scope. Instead, `worldgen/shafts` carves shafts at the **same (x, y) on every z** (§5), so any cross-level route decomposes deterministically into per-level legs: path to the shaft cell → switch z (same cell) → path onward. The order queue chains legs (`MoveToShaft`, `SwitchZ`, `MoveTo(target)`), each leg an ordinary intra-level A* request on the agent's `NavMapName`. No new engine pathing; the only engine dependency is the per-level `NavMapName` above. **Future work:** a `LayeredNavigationGraph` (per-map grids + ladder edges, hierarchical A* over the stack) if a template someday needs a single cross-level path request. |
| Z-level switching & entity z-tick gating | template-local (`ZLevelController`, entity `Z` field) | No engine code needed: toggling `map.IsEnabled` already removes the map from render (`TileMapRenderSystem.cs:245`) while colliders per-map remain valid (`TileMapColliderSystem.cs:98-100`); `ActiveMapIndex` is a plain property (`GameScene.cs:72`). |
| Runtime worldgen fill | template-local (`WorldGen` script over `NoiseComponent.TryGetSampler` + `Map.SetTileData`) | No engine code. Perf note from the component docs: resolve the sampler **once** per fill loop (`NoiseComponent.cs:15-17`) — `Sample01` reloads the graph per call. |
| Inventory/tech/stat/raid/day-night logic | template-local | Inventory panel uses `ListBoxComponent` + `UIDragDropComponent`; day/night lerps `AmbientLight2D`; raids are a scripted spawner feeding `PathfinderComponent`. Genre logic stays out of `Engine/`. |

Optional polish (not required): a `SpriteFont`-independent worldgen progress overlay is just UI; nothing else blocks the slice.

## 5. Z-level & worldgen design (the centerpiece)

**The 3D field.** One `.noise` graph per field, authored in the noise editor (`noise.save`, validated with `noise.preview`), all sampled through one bound `NoiseComponent` per sampler (or one `WorldGen` entity with several sampler-resolved graphs):

1. **`worldgen/terrain3d`** — `noise.fbm` (perlin base) → `noise.warp` → `noise.remap`/`noise.curve` → output 0..1. Sampled `Sample01(x*cellScale, y*cellScale, z)`: same continuous field evaluated at each z-slice, so the three levels are *coherent slices of one 3D world*, not three random maps.
2. **Thresholds per z (template rules, not engine):** z0 surface — low band = water (`hasCollider`), mid = grass/dirt, high = stone outcrops; z1 caverns — `density > carve` = rock (`hasCollider`), else carved air, with `noise.fbm ridged` banding for cave walls; z2 magma — like z1 plus lava pools in the low band. Deeper z multiplies the density value (caves get tighter, ores richer).
3. **`worldgen/ores`** — `noise.worley` (cellular veins) + threshold by z: copper only in z1, iron rare in z1 / common in z2, plus surface stone. Vein cells get an ore-node entity + a collider tile.
4. **`worldgen/shafts`** — `noise.worley` cell centers above a fixed threshold, evaluated at *all three z* → a connected vertical column carved with a Ladder marker tile so levels interlink; guaranteed by taking the top-N worley cells deterministically if the threshold comes up empty. **The shafts are deliberately the same (x, y) on every level** — that single column invariant is what makes cross-z movement decomposable (§4): to travel, an agent only ever needs an intra-level path to a shaft cell, then the z switch keeps it in the same cell.
5. **Determinism:** the sampler is deterministic per graph; the template folds the seed into sample coordinates (`x + seed*offset`) so "New World" from the same seed reproduces tile-for-tile (doc 28's seeded-generation precedent, [28-card-roguelite-template.md](28-card-roguelite-template.md) §3).

**Fill order (WorldGen script, `Start` on a `World` entity):** clear three maps → per z, per cell: sample terrain3d (+ores/shafts) → `Map.SetTileData` with the matching `TerrainTiles.database` row (collider + tags) → after the loops spawn resource entities on eligible cells → bump `Map.Version` per map so colliders and nav grids build once. Grass/tree/ore decoration follows the tile row's `Tags`.

**Playing the z story:** a ladder interaction (`InteractionComponent` → `ZLevelController.SwitchZ`) disables the current map, enables the next, sets `ActiveMapIndex`, keeps the player's cell x/y (world transform translated by the level offset), and the camera follows. Entities tick only on their z. With §4's `NavMapName` change, a CaveCrawler chases the player *while the surface map is disabled* — the demo that proves the engine addition — and the player's own z-travel is just chained intra-level legs through a shaft column (§4).

**Cross-z chase, scoped honestly:** enemies do *not* autonomously path across levels in the slice. A CaveCrawler chases within the Caverns; if the player escapes up a shaft mid-raid, raiders path to the shaft entrance and **linger there** (a readable "they found the ladder" behavior, achievable with intra-level A* only). The leg-chained full pursuit (raider takes the shaft down and continues hunting) is the optional stretch demo of the §4 decomposition and is cuttable without touching any done criterion.

**Z maps don't share world space.** Because `TileMapColliderSystem` builds fixtures for **all** `SceneMaps` at once (`TileMapColliderSystem.cs:98-100`), three same-origin stacked maps would physically collide *across* levels (a z1 rock at the player's world position blocks the z0 player) and off-level entity sprites would overdraw. The slice therefore parks each level at its own `Map.Origin` x-offset (e.g. z0 at 0, z1 at 4096, z2 at 8192 px — `Map.cs:340`): each level is a fully independent physics/render space, the camera just views the active level, and `ZLevelController.SwitchZ` translates entities between offsets. All cell↔world math stays per-map (`NavigationGrid` already delegates to `MapGridMath` with the map's own `Origin`), so the `NavMapName` change (§4) is unaffected — cell math resolves against the agent's target map. Template cost: one offset constant + the switch translation; no engine change. (Alternative considered: Aether collision-group filtering per z — needs per-map collider tagging in `TileMapColliderSystem`, a bigger engine change for no template benefit here.)

**Day/night + raids:** `DayNightCycle` script lerps `AmbientLight2D` colour/intensity over a session day (surface only; caves are always lit by the lighting setup); at nightfall `RaidDirector` spawns a pack at the surface edge and feeds the leader's `PathfinderComponent` the camp position — walls built that day visibly change the raid's pathing.

## 6. Databases (all tuning is a row edit, doc 26 §3 pattern)

| Database | Row type | Rows | Fields |
|---|---|---|---|
| `TerrainTiles.database` | `TileDataComponent` | ~12 | tile size/type, `hasCollider`, `Tags` (`water`, `lava`, `rock`, `shaft`, `orebed`, …) |
| `Resources.database` | `ResourceNodeDataComponent` | 8 | node HP, required tool tier, required tool kind, yields (item row + count), respawn seconds, z-level, icon slice/tint |
| `Items.database` | `ItemDataComponent` | ~16 | kind (Material/Tool/Weapon/Food), tool tier, gather multiplier, damage, durability, food value, stack, icon slice/tint |
| `Recipes.database` | `RecipeDataComponent` | ~10 | station (None/Workbench/Furnace), ingredient rows + counts, output row + count, craft time, required tech |
| `Buildings.database` | `BuildingDataComponent` | ~6 | footprint WxH, max HP, cost rows, build seconds, required tech, provides light/station flag, icon slice/tint |
| `Tech.database` | `TechDataComponent` | ~12 | title, branch (Crafting/Building/Character), tech-point cost, prerequisite rows, unlocks (recipe/building row names), description |
| `Enemies.database` | `EnemyDataComponent` | 4 | max HP, damage, move speed, aggro radius, attack cooldown, XP reward, loot rows, home z, night-raid flag |
| `Stats.database` | `StatDataComponent` | 4 | per-point gain, starting value, cap, display name |

Entity GUIDs use a fixed pattern (`c1000000-0000-4000-8000-0000000000NN`) for GameEvent targets, mirroring docs 26/32.

## 7. Human editor workflow showcased

Noise editor (author terrain3d/ores/shafts graphs, `noise.preview` the fields) → Tilemap tool (three base maps, ruleset autotile) → Database tool (§6 tables) → Prefab editor (nodes, buildings, enemies) → Scene editor (three stacked maps, World entity, HUD canvases, lighting rigs, ladder/interactions) → ShaderGraph (ore sparkle, lava shimmer) → Input tool → viewport Play.

## 8. Agent authoring workflow (MCP/CLI recipe)

1. `project_create`/`project_open` → `files_import` (packs, fonts, audio) → `spritesheet_save` (terrain, units, nodes, UI) → `scripts_reload_types` after script changes.
2. `noise.save` for the three graphs (validated with `noise.validate`/`noise.preview`) → `map_create` x3 (Square) → tile database + rulesets.
3. `database_create`/`database_row_add`/`database_row_set` for §6 → `prefab_save` for nodes/buildings/enemies → `component_add`/`property_set` (NoiseComponent on the World entity, `ShaderComponent.EffectPath`, lighting, UI canvases); script components `IsActive: true` (doc 26 gotcha b).
4. Scripts: `files_create_script` (WorldGen, ZLevelController, Harvester, Crafter, InventoryController, TechController, StatsController, DayNightCycle, RaidDirector, EnemyBrain, BuildPlacer, SurvivalRuntimeUtil) → `scenegraph_validate`.
5. Engine addition lands first (§4) with `Engine.Tests` coverage; then `build_jobs_start`, `simulation_play` + `viewport_screenshot` per z-level and day/night states, `testrunner_run` for worldgen/tool-tier/tech assertions.

## 9. Assets (CC0 — record in [30-licensing-and-credits.md](30-licensing-and-credits.md))

All CC0, mirroring doc 26 §8 (`CREDITS.md` + `Licenses/` per template). Local root: `D:\GameDevelopment\MyAssets\free assets\`.

- **`kenney_tiny-town`** — surface terrain (proven import, doc 26).
- **`kenney_tiny-dungeon`** — cavern/magma tiles + cave fauna and props (proven import, doc 26).
- **`kenney_micro-roguelike`** (Colored set) — player character, enemies (crawler/stalker/raiders), ore/tree/bush/fiber nodes. Confirm frame size at import; 16px convention is the target.
- **`kenney_pixel-ui-pack`** — HUD panels, inventory/crafting/tech panels, hotbar cursor.
- **`kenney_kenney-fonts`** — **Kenney Future.ttf** (HUD labels/panels; Narrow for dense lists) + **Kenney Blocks.ttf** (level/XP numerals, tech costs, title). Owner note: Future/Blocks are the most readable pair; keep doc 26's `SpriteFont.Spacing` fix.
- **`kenney_input-prompts-pixel-1-bit`** — control legend.
- **`400 Sounds Pack (Chequered Ink)`** — chop/mine/craft/build/level-up/combat SFX; synthesize gaps as template-authored CC0 (doc 26 precedent).
- **`Exploration Theme` (Cleyton Kauffman, CC0)** — one continuous looping world track (`music_world.wav`, replaced 2026-12-17; the previous Panchout track was CC BY 4.0 and must not ship); never changes or restarts on view-z steps.
- Template-authored CC0: derived terrain strips (surface/cavern/lava variants), tool tier sprites (tinted bases are fine), ladder marker, any synthesized SFX.

## 10. Done criteria

- Playable end-to-end: seeded world generation fills all three maps → gather (tier-gated) → craft tools/stations → build base → level up → spend tech + stat points → survive a night raid → descend to Caverns, fight fauna, mine iron.
- **Z story complete:** z switch swaps map visibility + `ActiveMapIndex` with colliders intact; agents path on non-active maps via `NavMapName` (engine change tested headless); WorldGen from the same seed reproduces the same world; shaft columns align across z and the z-travel order queue (leg-chained intra-level A*) gets the player from surface to Caverns and back.
- All gameplay tuning in database rows; tech tree is rows + one UI panel; scenes bind rows/entities/events only.
- No engine-coupled editor code; survival logic lives only in `Content/Assets/Scripts/` (`Survival.Gameplay`).
- Headless suite green (`Engine.Tests/SurvivalTemplateTests.cs`: manifest, databases, three maps present, worldgen determinism (same seed → same tiles), tool-tier gating, crafting round-trip, tech purchase + prereqs, leveling allocation, build placement + nav-grid rebuild, z switch coherence, cave chase on non-active map, night raid pathing, fonts/licenses), `Survival.Desktop` builds, content build succeeds, `scripts/build.ps1` includes `Survival.Gameplay.csproj` (pattern: `scripts/build.ps1:30-31`), `CREDITS.md` + `Licenses/` present (doc 30).

## 11. Implementation notes (2026-12-16)
- **Engine additions:** `TileDataComponent.IsSlope`; `ITileMapSource` + `Map.SetTileSource`/`SetSliceZ`/`InvalidateTileSource` (runtime slice data routed through `GetGridValue`/`GetTileData`/`IsCellColliderSolid`/tag queries, chunk invalidation on slice change); `Map.Tint`/`Opacity`/`RenderColor` applied at draw time without rebaking; `TileMapSerializer` Tint/Opacity DTO fields; `TileMapRenderSystem` slice reads + draw-time tinting; `LayeredNavigationGrid`/`LayeredCell` cross-layer A* with slope-gated vertical edges (`Engine.Tests/LayeredNavigationGridTests.cs`, `TileMapSourceTests.cs`); `PathfinderComponent.NavMapName` + per-map cache coverage remains (`Engine.Tests/MultiMapPathfindingTests.cs`).
- **Template:** `Templates/Survival/` ships `World.scene` with five display maps `Display0..Display4`, the three `worldgen/*` noise graphs, eight databases (TerrainTiles, Resources, Items, Recipes, Buildings, Tech, Enemies, Stats), CC0 textures/spritesheets/fonts/audio, `CREDITS.md` + `Licenses/`, and `Survival.Gameplay`/`Survival.Desktop` projects.
- **Gameplay scripts (`Content/Assets/Scripts/`):** `WorldGen` + `SurvivalWorldSource` (seeded 8-layer 3D-noise fill, slope columns flagged `IsSlope`, cached layered nav grid, deterministic resources/fauna/player spawn, regenerable), `ZLevelController` (view-only slice stack `,`/`.` with offset/dim/opacity, continuous `music_world` loop that never switches), `ClickMoveController` (active-camera mouse pick, layered path following, real player z changes only on slopes), `EnemyBrain` (ticked by `WorldGen`, layered pathing across off-view layers), `Harvester`, `Crafter`, `InventoryController`, `TechController`, `StatsController`, `BuildPlacer` (cell-source wall painting + nav/map invalidation + stations/lights), `DayNightCycle`, `RaidDirector`, `SurvivalHud` (modern dark-glass `ui_hud_*` panels, spacing-tuned 44-72 TextSize labels, inventory-integrated clickable recipe buttons sorted craftable-first; BuildPlacer + BuildButtonComponent render the B-menu as clickable building buttons sorted buildable-first), and typed data/state components.
- **Verification:** `Engine.Tests/SurvivalTemplateTests.cs` (20 tests) green; with `LayeredNavigationGridTests`, `TileMapSourceTests`, `MultiMapPathfindingTests` and `PathfindingComponentRoundTripTests`: 39/39 passing. `Survival.Desktop` builds; content build reports 0 failed items; `scripts/build.ps1` includes `Templates/Survival/Source/Survival.Gameplay/Survival.Gameplay.csproj`.

## See also

[../00-status-and-scope.md](../00-status-and-scope.md) · [../02-ecs.md](../02-ecs.md) · [../04-databases.md](../04-databases.md) · [../09-build-and-content.md](../09-build-and-content.md) · [../22-agent-mcp-tools.md](../22-agent-mcp-tools.md) · [25-platformer-template.md](25-platformer-template.md) · [26-topdown-rpg-template.md](26-topdown-rpg-template.md) · [28-card-roguelite-template.md](28-card-roguelite-template.md) · [29-doomlike-raycast-template.md](29-doomlike-raycast-template.md) · [30-licensing-and-credits.md](30-licensing-and-credits.md) · [32-rts-template.md](32-rts-template.md)
