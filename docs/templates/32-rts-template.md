# 32 — RTS Template Plan

Status: **Implemented (slice complete, 2026-12-16).** Ships as `Templates/Rts/` (project + `Rts.Gameplay` + `Rts.Desktop`), per the packaging rules in [25-platformer-template.md](25-platformer-template.md) §1 and the project layout proven by [26-topdown-rpg-template.md](26-topdown-rpg-template.md) (`Content/ProjectManifest.db`, `Content/GameplayInput.inputactions`, scenes/maps/databases/scripts under `Content/Assets/`, `Source/<Name>.Desktop` + `Source/<Name>.Gameplay`, `CREDITS.md` + `Licenses/`). Universal code lands in `Engine/ECS` / `Engine/Gameplay`, never in the template (`FlowFieldPathfinder`, `FlowFieldComponent`, `FlowFieldPathfindingSystem`, `AgentAvoidanceComponent`, `AgentAvoidanceSystem`, and the `PathfindingSystemBase` request budget). **The pathfinding showcase is the centerpiece — see §5 and the implementation notes in §12.**

## 1. Purpose

- **Showcase:** real-time strategy core loop end-to-end — mouse selection and contextual orders, group pathfinding (per-unit A* **and** a new flow-field path for large groups with local separation), a *living* navigation grid that rebuilds when the map changes, database-driven units/buildings/resources/waves, runtime prefab spawning, shader-driven fog-of-war and crystal pulse, camera pan/zoom with map limits, minimap, and production/building placement.
- **Baseline:** starting point for AoE/StarCraft-likes (square-grid top-down; isometric variants fall out of doc 27's iso work).
- **Learning path:** the flagship pathfinding demo — three escalating tiers (single A* → dynamic grid → flow field + separation) plus a debug toggle so learners can *see* the difference between the algorithms on the same map.

## 2. Scope — vertical slice

- **One map** `Skirmish_SkirmishMap.yaml` (64x48 cells, 16px, square grid, collision enabled): grass/dirt plains, a river splitting the map with **two fords** (chokepoints the pathfinding tiers demonstrably route through), rock walls, scattered **crystal nodes** (the single resource).
- **Two factions:** Blue player (bottom-left base) vs Red AI (top-right camp, wave-based scripted spawner — no real AI).
- **Player units** (3): `Worker` (harvest → carry → deposit at the Command Center; constructs buildings), `Soldier` (melee), `Archer` (ranged). **Enemy units** (2): `Raider` (fast melee), `Brute` (slow, tanky).
- **Buildings:** `CommandCenter` (pre-placed; trains Workers, is the deposit point, defeat condition), `Barracks` (buildable by a Worker; trains Soldiers/Archers). Enemy `Camp` (pre-placed, victory condition when destroyed, spawns waves).
- **Economy & build:** select Worker → command card `Build` → placement ghost snapped to the grid (green/red validity: cells free, walkable, no units) → construction site prefab → Worker walks over and builds over time → on completion the footprint cells are painted collider tiles (`Map.SetTileData`) and the nav grid rebuilds itself.
- **Orders:** LMB click select / drag-box multi-select / Shift add; RMB contextual (ground = move, crystal = harvest, enemy = attack, deposit point = return, own site = resume build); `Stop` (S); command-card buttons mirror all of it. No attack-move, control groups, stances, rally points, or formations beyond arrival scatter (recorded as future work).
- **Waves:** 3 escalating waves from the Camp (composition/interval/delay from `Waves.database`): Wave 1 = 3 Raiders after 45s, Wave 2 = 4 Raiders + 1 Brute 65s after Wave 1 starts, Wave 3 = 6 Raiders + 2 Brutes 65s after Wave 2 starts; Brutes push the fords. Win = Camp destroyed; lose = Command Center destroyed; win/lose overlays with a restart (`RequestSceneChange` to the same scene).
- **UI:** modern dark-glass HUD with 1280x720 pixel layout — top cards for crystals (icon + large Blocks count) and wave status, top-right **minimap** (framed terrain thumbnail + unit/building/crystal dots + camera rect, click-to-pan) under the `SKIRMISH` title, bottom-left selection card (icons + HP bar/readout), bottom-right 5-button command card with costs and context hotkeys (`1`/`2`/`3` Worker/Soldier/Archer, `B` Build, `S` Stop; gold Build, red Stop, blue train buttons, unaffordable costs tinted red), bottom-center compact controls legend, toast/placement cards, and win/lose overlay. Kenney **Future** for labels, **Future Narrow** for the legend, **Blocks** for big numerals/title; rendered glyph height is `TextSize/4` (content fonts bake at size 12, canvas scale is `TextSize/48`), so readable labels use 36-100. Same word-spacing restoration gotcha as doc 26 §10.
- **Out of slice:** multiplayer/networking (scope rule — none), save system, music beyond one looping track, tech tree, unit upgrades, formations, more buildings.

## 3. What already exists (verified against source)

| Capability | Anchor |
|---|---|
| A* pathfinder, 4/8-neighbor + corner-cut prevention | `Engine/Gameplay/Pathfinding/AStarPathfinder.cs:55` |
| `PathfinderComponent` (MoveSpeed, MovementMode, AllowDiagonals, StoppingDistance, PathSmoothing, AllowAgentOverlap, `RequestPath(Vector2)`) | `Engine/ECS/Components/PathfinderComponent.cs:60,72-144` |
| Kinematic/physics path-following systems | `Engine/ECS/Systems/PathfindingSystemBase.cs:34`; `KinematicPathfindingSystem.cs:31`; `PhysicsPathfindingSystem` |
| **Living nav grid:** `NavigationGrid` snapshot from `Map.IsCellColliderSolid`, auto-rebuilt when `Map.Version` changes | `Engine/Gameplay/Pathfinding/NavigationGrid.cs:29`; `Engine/ECS/Systems/PathfindingSystemBase.cs:89-103`; `Engine/Gameplay/Map.cs:635` |
| Square tile colliders (merged static fixtures) | `Engine/Gameplay/TileMapColliderSystem.cs:45` |
| Tile data: `hasCollider`, free-form `Tags`, per-tile GameEvent | `Engine/ECS/Components/TileDataComponent.cs:41,49,57` |
| Mouse position/delta + action map (DeltaX/DeltaY axes) | `Engine/Runtime/Input.cs:99,102`; `Engine/Runtime/InputActionMap.cs:96-97` |
| Screen→world conversion for click picking | `Engine/Utilities/Camera2D.cs:45` (`ScreenToWorld`), used by `UIInputSystem.cs:87`; scene camera `Engine/ECS/GameScene.cs:91` |
| Camera zoom + follow + **map-edge limits** | `Engine/ECS/Components/GameCameraComponent.cs:44,68-139` |
| Runtime entity spawning + prefab instantiation in play mode | `Engine/ECS/GameScene.cs:296-355` (`Spawn` overloads); `Engine/Runtime/PrefabRuntime.cs:78` |
| Tile↔world math (cell/world, neighbors) | `Engine/Gameplay/MapGridMath.cs:90,112,161,212-221` |
| Map tile read/write API | `Engine/Gameplay/Map.cs:694-738` (`GetTileAt`, `SetTileData`, `GetTileDataId`) |
| Shaders: per-entity `ShaderComponent` + typed params (incl. **Texture**) + built-in `Time`/`ScreenSize` uniforms, signature-batched | `Engine/ECS/Components/ShaderComponent.cs:25,44-66`; `Engine/ECS/Components/ShaderParameterValue.cs:30`; `Engine/ECS/Systems/ShaderParameterBinder.cs:105` (+ built-ins `:18-47`) |
| ShaderGraph authoring surface (`juicefx.save/validate`, `shader.reloadEffects`, `shader.params.set`) | `Editor.Backend/Shaders/JuiceFxCommands.cs:33-63`; recipe in [25-platformer-template.md](25-platformer-template.md) §4 |
| UI: canvas/panel/label/image/**button**/listbox, Screen and **World** spaces | `Engine/ECS/Components/UI/` (`UICanvasComponent.cs:21`, `ButtonComponent.cs:14`, `UICanvasComponent.cs:59` `Space`) |
| Positional audio (pan + distance attenuation vs first enabled listener) | `Engine/ECS/Components/AudioComponent.cs:94-116`; `AudioSystem.ResolveListener/ApplySpatial` (`Engine/ECS/Systems/AudioSystem.cs:695-723`) |
| Databases at runtime (`scene.Database`, name/id row lookup, runtime row edits possible — no change events) | `Engine/Runtime/DatabaseManager.cs:13-168`; `Engine/ECS/GameScene.cs:96`; `Engine/Collections/Database.cs:49-63` |
| GameEvent target+method dispatch (order/UI wiring) | `Engine/Runtime/GameEvent.cs:63-80` |
| Headless test loop | `Engine/Runtime/GameHost.cs:766` (`RunFrames`) |
| Template-local system registration tool | `lifecycle.addSystem`/`addManager` (`Editor.Backend/Scenes/LifecycleCommands.cs:43`) |

**Confirmed absent in `Engine/`** (surveyed, no matches): flow fields, steering/boids/separation, group or formation movement, selection systems, minimap, fog of war, factions/teams, rally points, path-request budgets. Everything RTS-shaped below the unit level is composed from the building blocks above.

## 4. Engine gaps & proposed additions

| Addition | Home | Notes |
|---|---|---|
| **Flow-field pathfinding** — the slice's engine lift | `Engine/Gameplay/Pathfinding/FlowFieldPathfinder.cs` (field build: BFS/Dijkstra over a `NavigationGrid` snapshot → integrated distance field → per-cell direction vectors) + `Engine/ECS/Components/FlowFieldComponent.cs` (`TargetCell`, state, `FieldsShared: true` so many units subscribe to one field) + `Engine/ECS/Systems/FlowFieldPathfindingSystem.cs` (registered in the `SystemsManager` ctor after the pathfinding pair, the `PathFollowerSystem` precedent from [25-platformer-template.md](25-platformer-template.md) §4) | One target (a cell or entity anchor) → one field → N followers. Reuses the same walkability snapshot and `Map.Version` rebuild contract as the A* pair (`PathfindingSystemBase.cs:89-103`). Field math is headless-testable (`BuildField`/`DirectionAt` vs hand-built expectations + a chokepoint map where the field must route through the ford), mirroring the A*/`NavigationGrid` test patterns. Kill the field when the last subscriber detaches or the target dies; fields are invalidated by `Map.Version` bumps like the grid. |
| **Agent separation (boids-lite)** | `Engine/ECS/Components/AgentAvoidanceComponent.cs` (`Radius`, `Weight`) + `Engine/ECS/Systems/AgentAvoidanceSystem.cs` (displacement pass after the pathfinding systems push movement; O(n²) over hooked agents with an early distance reject — fine at slice scale, spatial hash is future work) | Pure kinematic, no physics dependency; static Aether bodies keep the push-up pose contract. No path replanning on contact — separation is *cosmetic de-clumping*, not routing. Tests: field of N agents ordered through one ford must end within `Radius` spacing without stalling. |
| **Path-request budget** (small guard) | `Engine/ECS/Systems/PathfindingSystemBase.cs` (`BuildPendingPaths`, `:110,146-150`) | Today every pending A* request is built the same frame; a 40-unit wave repathing after a grid rebuild spikes. Cap expansions per frame (default generous, e.g. 8 requests/frame), FIFO remainder. Optional but cheap; do it while touching the file. |
| Drag-box selection, contextual orders, command card, minimap, wave AI, build placement, fog mask feed | template-local (`Rts.Gameplay`) | No engine surface needed: selection is `Camera2D.ScreenToWorld` + a world-space rect test over registered unit transforms; the minimap is a CPU-generated thumbnail texture (`Texture2D.SetData` from tile colors at load) + dot sprites on a World-space canvas; fog is a tiny 64x48 mask texture updated every ~0.25s and handed to the shader directly (see below). Keep genre logic out of `Engine/`. |

**Shader gotchas carried over from docs 25/27:** `ShaderComponent` is consumed by the **sprite** render path, not the tile renderer ([27-isometric-tactical-template.md](27-isometric-tactical-template.md) §4) — so all shader showcases live on *entities/overlay sprites*, never tiles. And the binder loads Texture-kind parameters only from static asset paths (`ShaderParameterBinder.cs:208`) while leaving uniforms with no stored value untouched (`:107-145`) — the fog mask must be pushed per-frame by template code via `shaderComponent.Effect.Parameters["FogMask"].SetValue(mask)`.

## 5. Pathfinding curriculum (the centerpiece)

The slice is designed so the same map tells the pathfinding story in three tiers, each visible in the shipped project and each headless-testable:

1. **Tier 1 — single-unit A\* (exists, zero new code):** right-click a lone unit → `PathfinderComponent.RequestPath` → string-pulled path (`PathSmoothing`, Bresenham LOS) → kinematic follow. This is the *player* order path for small selections.
2. **Tier 2 — the living grid (exists, zero new code):** the nav grid is a snapshot of `Map.IsCellColliderSolid`, and the base system rebuilds it whenever `Map.Version` changes. The template leans on this everywhere: building completion paints footprint collider tiles, crystal depletion clears its collider tile, so paths *replan around the changing world* with no template code — build a Barracks across a ford route and watch wave 3 reroute. Pitfall documented for learners: **entity colliders do not feed the nav grid** (only tiles do), which is exactly why buildings/resources are registered by painting tiles.
3. **Tier 3 — group movement (new, §4 additions):** enemy waves (and the player's multi-select move command) use one `FlowFieldComponent` per target with the `AgentAvoidanceSystem` de-clumping followers — streaming through the fords instead of 30 individual A* calls per frame.
4. **The learning toggle:** `F1` switches multi-unit move orders between per-unit A* and flow field; `F2` toggles the optional debug overlay (active-field direction arrows + separation rings), which is **off by default** so normal movement never shows pathfinding routes. The demo writes itself: select 20 soldiers, order them through the ford, toggle, watch behavior change. Implement the toggle purely as a template-side switch of which component the order processor feeds (`PathfinderComponent` vs `FlowFieldComponent`) — no engine branching.

## 6. Built-ins usage map

| Need | Built-in | Anchor |
|---|---|---|
| Unit orders & state | `ScriptComponent` (`Start`/`Update`), one per entity (doc 26 gotcha a); order state machine `Idle/Move/Harvest/Return/Attack/Build` in a `UnitController` per unit; `GameEvent` dispatch for UI→order wiring | `Engine/ECS/Components/ScriptComponent.cs:40-61`; `Engine/Runtime/GameEvent.cs:63-80` |
| Selection & picking | `Input.MousePosition` + `Camera2D.ScreenToWorld`; drag box over unit transforms; `InputActionComponent` for `Select`/`Command`/`Stop`/hotkeys | `Engine/Runtime/Input.cs:99`; `Engine/Utilities/Camera2D.cs:45` |
| Movement | Tier 1/2: `PathfinderComponent` + `KinematicPathfindingSystem`; Tier 3: `FlowFieldComponent` + `AgentAvoidanceComponent` (§4) | `Engine/ECS/Components/PathfinderComponent.cs:60`; §4 |
| World geometry & blocking | Square `Map` + `TileMapColliderSystem`; `TileDataComponent.hasCollider`/`Tags` (tags consumed by template systems, e.g. `resource`, `buildable`); ruleset autotile for shorelines | `Engine/Gameplay/TileMapColliderSystem.cs:45`; `Engine/ECS/Components/TileDataComponent.cs:41,49` |
| Dynamic world → nav grid | `Map.SetTileData` on build-complete/deplete → `Map.Version` bump → `NavigationGrid` auto-rebuild | `Engine/Gameplay/Map.cs:719,635`; `PathfindingSystemBase.cs:89-103` |
| Units/buildings from prefabs | Author unit/building prefabs in the editor; runtime spawn via `GameScene.Spawn` / `PrefabRuntime.InstantiatePrefab` (wave spawner, production, construction sites) | `Engine/ECS/GameScene.cs:296-351`; `Engine/Runtime/PrefabRuntime.cs:78` |
| Data-driven tuning | Typed `DataComponent` rows + `DataRowSlotComponent` slots on units/buildings/nodes; rows carry stats **and** sprite slice/tint (doc 26 §3 pattern); runtime row reads via `scene.Database` | `Engine/Runtime/DatabaseManager.cs:13-168`; `Engine/ECS/GameScene.cs:96` |
| Camera | `GameCameraComponent` (Zoom, map limits, Smoothing) on a free `Camera` entity panned by a `CameraRig` script (WASD/arrow + edge-scroll, wheel zoom); `AudioListenerComponent` co-located for positional SFX | `Engine/ECS/Components/GameCameraComponent.cs:44,95-139`; `Engine/ECS/Components/AudioListenerComponent.cs:10` |
| Shaders | Crystal pulse + water-sparkle overlays + fog dimming via `ShaderComponent` + `juicefx.save` graphs (time-driven brightness / uv scroll / `FogMask` texture sample + step); selection indicator is a plain ring sprite + tint (no shader on units) | `Engine/ECS/Components/ShaderComponent.cs:25-66`; `Editor.Backend/Shaders/JuiceFxCommands.cs:33-63` |
| UI | `UICanvasComponent`/`PanelComponent`/`LabelComponent`/`UIImageComponent`/`ButtonComponent` (command card, selection panel, resource counter, wave timer, win/lose overlays) + **World**-space `MinimapCanvas` | `Engine/ECS/Components/UI/`; `UICanvasComponent.cs:59` |
| Audio | `AudioComponent` (positional for harvest/combat/deposit SFX; `IsLooping` music track) | `Engine/ECS/Components/AudioComponent.cs:77,94-116` |
| Session restart | `RequestSceneChange` to the same scene = full state reset | `Engine/ECS/GameScene.cs:34` |

## 7. Databases (all tuning is a row edit, doc 26 §3 pattern)

| Database | Row type | Rows | Fields |
|---|---|---|---|
| `Units.database` | `RtsUnitDataComponent` | 5 (Worker, Soldier, Archer, Raider, Brute) | faction, max HP, damage, attack range/cooldown, move speed, harvest rate, carry capacity, build rate, cost (crystals), train time, icon sheet/slice/tint |
| `Buildings.database` | `RtsBuildingDataComponent` | 3 (CommandCenter, Barracks, Camp) | footprint WxH, max HP, cost, build time, produces (unit row names + queue depth), deposit flag, isVictoryTarget flag, icon slice/tint |
| `Resources.database` | `RtsResourceNodeDataComponent` | 2 (CrystalNode, CrystalNodeRich) | amount, harvest rate multiplier, sprite slice |
| `Waves.database` | `RtsWaveDataComponent` | 3 | delay before start, spawn interval, unit row composition (name + count), spawn point |
| `TerrainTiles.database` | `TileDataComponent` | 11 | tile size/type, `hasCollider`, `Tags` (`water`, `rock`, `ford`, `resource`, `buildable`) |

Row/slot classes are prefixed `Rts*` (`RtsUnitDataComponent`, `RtsBuildingDataComponent`, `RtsResourceNodeDataComponent`, `RtsWaveDataComponent`, `RtsDataRowSlotComponent`; the placement script class is `RtsBuildPlacer`) so template-local short names never collide with other templates' assemblies (TopDownRpg `DataRowSlotComponent`, IsoTactics `UnitDataComponent`, Survival `BuildingDataComponent`/`ResourceNodeDataComponent`/`BuildPlacer`) when the full headless suite loads all template gameplay assemblies in one process.

Rows are authored, not generated (slice scale); entity GUIDs use a fixed pattern (`b1000000-0000-4000-8000-0000000000NN`) for GameEvent targets, mirroring doc 26's convention.

## 8. Human editor workflow showcased

Tilemap tool (paint terrain, river, fords, rock; ruleset autotile shores) → Database tool (unit/building/resource/wave rows) → Prefab editor (units, construction site, crystal node) → Scene editor (bases, nodes, camera, listener, HUD canvases, GameEvent wiring) → ShaderGraph (pulse/sparkle/fog graphs) → Input tool (select/command/pan/zoom) → viewport Play.

## 9. Agent authoring workflow (MCP/CLI recipe)

1. `project_create`/`project_open` → `files_import` (packs, fonts, audio) → `spritesheet_save` (terrain, units, crystals, UI) → `scripts_reload_types` after script changes.
2. `map_create` (Square) → tile database + `map_ruleset_*` → paint terrain/river/fords via `map_tile_value_set`.
3. `database_create`/`database_row_add`/`database_row_set` for §7 tables → `prefab_save` for units/buildings/nodes → `component_add`/`property_set` for slots, `ShaderComponent.EffectPath`, `GameCameraComponent` limits, UI canvases; keep script components `IsActive: true` (doc 26 gotcha b).
4. Scripts: `files_create_script` (SelectionManager, OrderProcessor, UnitController, CameraRig, BuildPlacer, Producer, WaveDirector, MinimapController, FogMaskFeed, RtsRuntimeUtil) → `scenegraph_validate`.
5. Engine additions land in `Engine/` first (§4), with `Engine.Tests` coverage; then `build_jobs_start` content build, `simulation_play` + `viewport_screenshot` per §5 tier states, `testrunner_run` for path results.

## 10. Assets (CC0 — record in [30-licensing-and-credits.md](30-licensing-and-credits.md))

All CC0, mirroring doc 26 §8 (`CREDITS.md` + `Licenses/` per template). Local root: `D:\GameDevelopment\MyAssets\free assets\`.

- **`kenney_tiny-town`** — terrain/base tiles (proven import path from doc 26).
- **`kenney_micro-roguelike`** (Colored set) — worker/soldier/archer/raider/brute units, crystal nodes, camp props. Confirm exact frame size at import; doc 26's 16px convention is the target.
- **`kenney_monochrome-pirates`** — *optional* second-faction tint source / decorative props; cut first if import effort balloons.
- **`kenney_pixel-ui-pack`** — panels, command-card buttons, selection frame, cursor.
- **`kenney_kenney-fonts`** — **Kenney Future.ttf** (HUD labels/panels; Narrow variant for tight panels) and **Kenney Blocks.ttf** (resource counter, wave timer, title/win/lose). Owner note: Future/Blocks are the most readable pair. Keep doc 26's `SpriteFont.Spacing` restoration fix.
- **`kenney_input-prompts-pixel-1-bit`** — control legend.
- **`400 Sounds Pack (Chequered Ink)`** — select/ack, harvest, deposit, build-complete, combat, wave horn SFX; synthesize any missing ones as template-authored CC0 (doc 26 precedent).
- **`Free Music Pack (1-50) (Clement Panchout)`** — one looping track (`AudioComponent.IsLooping`).
- Template-authored CC0: selection ring, minimap dots/camera rect, fog mask handling, any derived strips (e.g. `units.png` sliced from micro-roguelike).

## 11. Done criteria

- Playable end-to-end: select/multi-select, contextual RMB orders, harvest→deposit economy, worker-built Barracks, production, 3 waves, win/lose + restart.
- **Pathfinding story complete:** Tier 1/2 run entirely on existing engine code; the flow-field + separation additions land in `Engine/ECS`/`Engine/Gameplay` with headless tests (chokepoint routing, field correctness, spacing, budget); F1 toggle + debug overlay work in play mode.
- Dynamic-grid proof on camera: build completion and crystal depletion visibly reroute units (no template pathing code involved).
- All gameplay tuning in database rows; scenes only bind rows/entities/events.
- No engine-coupled editor code; template logic lives only in `Content/Assets/Scripts/` (`Rts.Gameplay`).
- Headless suite green (`Engine.Tests/RtsTemplateTests.cs`: manifest, databases, tile databases/map, selection rect, A* order, grid rebuild after `SetTileData`, flow field vs A* on the ford map, wave stream + separation spacing, build placement validity, economy round-trip, win/lose, fonts/licenses), `Rts.Desktop` builds, content build succeeds, `scripts/build.ps1` includes `Rts.Gameplay.csproj` (alongside the existing entries, `scripts/build.ps1:30-31`), `CREDITS.md` + `Licenses/` present (doc 30).

## 12. Implementation notes (2026-12-16)

### What landed

- **Engine:** `Engine/Gameplay/Pathfinding/FlowFieldPathfinder.cs` (`FlowField`, `BuildField`, `DirectionAt`), `Engine/ECS/Components/FlowFieldComponent.cs`, `Engine/ECS/Systems/FlowFieldPathfindingSystem.cs` (shared per-target-cell fields, `Map.Version` rebuilds, last-subscriber teardown), `Engine/ECS/Components/AgentAvoidanceComponent.cs`, `Engine/ECS/Systems/AgentAvoidanceSystem.cs` (O(n²) kinematic separation), and `PathfindingSystemBase.MaxPathRequestsPerFrame` (default 8, FIFO remainder). `FlowFieldPathfindingSystem` + `AgentAvoidanceSystem` register in `SystemsManager` directly after the pathfinding/path-follower band; `ScriptComponentSystem` snapshots its entity cache so scripts can spawn/destroy entities during `Update` (required by wave/production/site prefab spawning).
- **Project:** `Templates/Rts/` complete with `Content/ProjectManifest.db` (`Skirmish.scene` startup), `Content/GameplayInput.inputactions`, `Skirmish.scene` + `Skirmish_SkirmishMap.yaml` (64x48, 16px, square, two fords, river, rock walls, 8 crystal nodes), five databases (`Units` 5, `Buildings` 3, `Resources` 2, `Waves` 3, `TerrainTiles` 11), eleven prefabs (`Worker`, `Soldier`, `Archer`, `Raider`, `Brute`, `CrystalNode`, `CrystalNodeRich`, `BarracksSite`, `Barracks`, `CommandCenter`, `Camp`), three `.fx` effects (`crystal_pulse`, `water_sparkle`, `fog_of_war`), fonts `Kenney Future`, `Kenney Future Narrow`, `Kenney Blocks`, synthesized CC0 SFX + `music_loop.wav`, `CREDITS.md`, and `Licenses/`. `scripts/build.ps1` includes `Templates/Rts/Source/Rts.Gameplay/Rts.Gameplay.csproj`.
- **Template scripts (`Content/Assets/Scripts/`):** `RtsDataComponents.cs` (typed database rows `RtsUnitDataComponent`/`RtsBuildingDataComponent`/`RtsResourceNodeDataComponent`/`RtsWaveDataComponent` + `RtsDataRowSlotComponent`), `UnitController` (Idle/Move/Harvest/Return/Attack/Build state machine, A* + flow-field orders, friendly pass-through weights, idle auto-engage for Soldier/Archer, footprint-aware building reach, combat with attack scale-pop animation, economy, construction), `Producer` (queue/train from prefabs, construction completion painting footprint collider tiles), `CrystalNode` (amount + depletion clearing its collider tile + grid visual), `SelectionManager` (click/drag/shift selection, world rect test), `OrderProcessor` (contextual RMB orders, Stop, context hotkeys 1/2/3 train + B build, F1 movement toggle, F2 debug overlay toggle, command-card GameEvent methods, R restart), `BuildPlacer` (`RtsBuildPlacer`: grid-snapped ghost + validity + site spawn/worker order), `WaveDirector` (3 data-driven waves, staggered prefab spawns, shared flow-field group orders), `CameraRig` (WASD/edge/stick pan, wheel/Q-E zoom, map limits), `MinimapController` (CPU terrain thumbnail, dots, camera rect, click-to-pan on World-space `MinimapCanvas`), `FogMaskFeed` (64x48 visibility/explored mask pushed to `FogMask`), `RtsHud` (resource/wave/selection/command card/legend/win-lose overlay), `RtsOverlaySystem` (thin selection outline + corner brackets, unit health bars, drag box; optional F2 debug field arrows + separation rings), `RtsRuntimeUtil` (`RtsRuntime` session state + lookup/prefab/audio/font helpers).

### Verification

- **Engine tests:** `Engine.Tests/FlowFieldPathfindingTests.cs` - 8 tests green (field integration costs/directions, chokepoint gap routing, blocked-target fallback, shared-field followers + teardown, `Map.Version` rebuild, avoidance weighting/immovability, chokepoint stream spacing without stalls, A* request budget FIFO).
- **Template tests:** `Engine.Tests/RtsTemplateTests.cs` - 16 tests green: manifest/input map/databases, map/tiles/colliders + A* fords, scene wiring (prefabs/shaders/fonts/audio/HUD/credits + ASCII-glyph and canvas-offset regressions), selection rect/shift add/command card, command-card hotkeys (1/2/3 train, B build, labels), player combat units auto-acquiring nearby enemies + melee building reach, friendly units passing head-on / occupying targets without blocking, single-unit A* order arrival, F1 flow-field vs A* group move toggle + F2 debug overlay toggle, unit attack scale-pop animation, harvest→deposit + crystal depletion tile clear + grid rebuild, flow field vs A* ford routing, build placement validity + completion collider painting + CommandCenter production, wave stream with shared field + separation spacing + grid invalidation, win/lose overlays + restart scene change, minimap thumbnail/dots/camera rect/click-to-pan + fog mask feed + camera limits/zoom.
- **Builds:** `Rts.Gameplay` and `Rts.Desktop` build; headless content build succeeds with 0 failed (the usual raw-map sidecar importer warning, matching the other templates).

### Design decisions / notes

- **All tuning lives in database rows;** scenes/prefabs bind rows through `DataRowSlotComponent`. Tiles, units, buildings, resources and waves are editable without touching scripts.
- **Tile-only collider contract:** buildings and crystals paint/clear map tiles through `Map.SetGridValue` + `Map.SetTileData` so `Map.Version` bumps and the existing `NavigationGrid`/`FlowFieldPathfindingSystem` rebuild automatically (entity colliders never feed the nav grid).
- **Audio is fully template-authored CC0:** the local third-party audio folders carry no license file to verify CC0 at import, so all 11 SFX and the looping track were synthesized (same precedent as docs 26/29); Kenney packs were verified CC0 against their bundled `License.txt` files.
- **Fonts:** Future for labels/buttons, Future Narrow for the dense controls legend, Blocks for resource/wave numerals and title/win/lose; runtime spacing restoration follows doc 26. TextSize is authored at ~4x the desired pixel height because content fonts bake at 12px while the canvas divides by 48. All HUD text is ASCII-only because the Kenney fonts throw on missing glyphs such as `·` and `—` (which blanks the live viewport); canvas children carry matching `XOffset/YOffset` so `TransformSystem` hierarchy sync never collapses the HUD. Panel/button/minimap textures are template-derived CC0 flat cards authored at exact screen sizes (1:1 crisp borders).
- **Feedback:** selection is a thin 1px outline + small corner brackets (never a filled ring over the unit art); living units show compact world-space health bars; melee/ranged attacks trigger a short ~0.16s scale pop; movement routes are hidden unless F2 debug overlay is enabled.
- **Future work (unchanged):** attack-move, control groups, stances, rally points, formations beyond separation, spatial-hash avoidance at larger scale, and a real enemy AI beyond scripted waves.

## See also

[../00-status-and-scope.md](../00-status-and-scope.md) · [../02-ecs.md](../02-ecs.md) · [../04-databases.md](../04-databases.md) · [../09-build-and-content.md](../09-build-and-content.md) · [../22-agent-mcp-tools.md](../22-agent-mcp-tools.md) · [25-platformer-template.md](25-platformer-template.md) · [26-topdown-rpg-template.md](26-topdown-rpg-template.md) · [27-isometric-tactical-template.md](27-isometric-tactical-template.md) · [28-card-roguelite-template.md](28-card-roguelite-template.md) · [29-doomlike-raycast-template.md](29-doomlike-raycast-template.md) · [30-licensing-and-credits.md](30-licensing-and-credits.md)
