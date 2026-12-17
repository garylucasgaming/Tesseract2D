# 27 — Isometric Tactical Template Plan

Status: **Implemented (slice complete, 2026-12-16).** Ships as `Templates/IsoTactics/` (project + `IsoTactics.Gameplay`), per the packaging rules in [25-platformer-template.md](25-platformer-template.md) §1.

## 1. Purpose

- **Showcase:** isometric maps end-to-end, turn-based tactical core, grid-aware pathfinding, database-driven unit stats, initiative turn HUD, fog via shader, custom scene system registration (`Systems:` list — the template's `TurnSystem` + `FogOfWarSystem`) as the extensibility demo.
- **Baseline:** starting point for tactics games (iso over top-down; top-down falls out of the same workflows by switching `GridType`).

## 2. Scope — vertical slice (shipped)

- 1 polished skirmish map, **The Sundered Bridge** (`SunderedBridge.scene`): 11×9 isometric grid (96 px diamonds), river choke point with a two-tile plank bridge, ruins, tree/rock blockers, enemy dais camp.
- 3 squad units (Warden, Ranger, Pyromancer) vs 4 raiders (2× Raider, Hexbow, Brute) — 6 database rows in `Units.database`.
- Initiative turn order (round queue sorted by `Initiative`), move + action (Attack or Wait), melee/ranged attack ranges, win/lose, restart, one greedy enemy AI (advances and attacks the nearest / weakest reachable squadmate).
- HUD: squad roster cards, turn-order rail, active-unit detail, target preview, action bar, toast, floating combat numbers, victory/defeat overlay. Shaders: `fog_of_war`, `water_shimmer` (plus `selection_pulse.fx` kept as an optional effect sample; the cursor itself is drawn directly as line segments).

## 3. What already exists (verified against source)

| Capability | Anchor |
|---|---|
| Iso grid math (cell↔world, diamond projection) | `Engine/Gameplay/MapGridMath.cs:90-96,128` |
| Iso runtime tile rendering | `Engine/Gameplay/TileMapRenderSystem.cs:230` |
| Iso-aware pathfinding | `Engine/Gameplay/Pathfinding/NavigationGrid.cs:50,132` |
| `GridType` serialization | `Engine/Serialization/TileMapSerializer.cs:64` |
| Iso viewport grid overlay + paint picking | `Engine.Frontend/Viewport/TilemapOverlayModel.cs:96,198-209` |
| `map_create` gridType enum (Square/DualGrid/Isometric) | `Editor.Backend/Maps/MapCommands.cs:200` |

## 4. Engine gaps & proposed additions

- **Iso tile colliders — LANDED (2026-12-15):** `TileMapColliderSystem` now generates one diamond footprint fixture per solid cell for `MapGridType.Isometric` (`Engine/Gameplay/TileMapColliderSystem.cs` — `CreateIsoFixture`/`PatchIso`/`RebuildIso`; diamond corners match `MapGridMath.CellToWorld(Isometric, x, y, tileSize, tileSize)`, i.e. exactly the render bounding box; CCW winding verified). DualGrid stays skipped. Tests: `Engine.Tests/TileMapColliderSystemTests.cs` (footprint, incremental paint/erase, falling-ball contact). Known consequence: the per-cell diamonds tile a 45° sawtooth surface — bodies slide along it (tile fixtures carry friction 0.2); no vertex-weld/one-way-iso refinement in this slice.
- **Entity-vs-tile draw order — LANDED (2026-12-15):** iso scenes now merge entity and tile draws into one painter's sequence keyed by **map-relative world Y** on both sides. The tile pass queues iso cells with a center-world-Y key instead of drawing them (`TileMapRenderSystem.DrawIsoCell` merge sink + `TileMapRenderSystem.IsoTileDraw`, `Engine/Gameplay/TileMapRenderSystem.cs:1138-1156`), and the sprite pass interleaves them with world sprites by the same key (`SpriteRenderSystem.DrawSprites` → `IsoDrawMerge.BuildOrder`, `Engine/Gameplay/IsoDrawMerge.cs`; handoff via `GameScene.Render`/`DrainIsoTileMerge`, `Engine/ECS/GameScene.cs:392-421`). A unit standing on a cell ties exactly with its own diamond (tiles draw first on ties) and the diamond one row down occludes it — walls and units interleave with no authoring work. Usage note: sprite depth = `TransformComponent.WorldPosition.Y`, so place a unit's anchor at the diamond center of the cell it stands on; sprites wider than one cell can still get painter artifacts (standard Y-sort limitation). Mixed scenes (iso + square/DualGrid maps) deactivate the merge entirely (`TileMapRenderSystem.cs:220-232`) and keep the legacy LayerOrder map-then-sprites order; chunked tile caching is bypassed for iso maps while merging (per-cell draws; fine for tactical-scale maps). Square/DualGrid scenes and edit mode are unchanged: the merge is iso-only and render-order identical in edit and play. Tests: `Engine.Tests/IsoDrawMergeTests.cs` (sort-key + merged-order decision + gate/chunked-decision, 14 tests).
- **Ruleset neighbor semantics in iso — VERIFIED, documented (2026-12-15):** `TileRulesetResolver` masks work purely in LOGICAL grid space and the 4/8-neighborhoods are grid-space (`MapGridMath.Neighbors4/8`, `MapGridMath.cs:212-231` — dir4 neighbors project to the screen diagonals on a 2:1 diamond). Masks are meaningful but visually rotated; template ships with variant-only autotile, per the original guidance — no engine fix.
- **Turn system — template-local:** `StateComponent` (phases) + a `TurnSystem` in `IsoTactics.Gameplay`, registered via `lifecycle_add_system` (curated tool exists). Genre-specific; stays out of core.
- **Fog-of-war:** shader over explored/unexplored cells; template-local; also a ShaderGraph-coverage test case (see doc 25 §4). **D4 audit verdict: COVERED for the shader half; the mask feed is template-local code** (audited 2026-12-14, [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) §2 D4). Author the graph via `juicefx.save` (dispatch): `shader.param.texture2d` named `FogMask` → `shader.sampleTexture` sampled at `shader.screenUv` (or tile uv) → `shader.math.smoothstep`/`step` on a channel → darken `shader.master` `BaseColor` (or `Alpha`). Do **not** set a component value for `FogMask`: `ShaderParameterBinder` only loads Texture-kind parameters by static asset path (`Engine/ECS/Systems/ShaderParameterBinder.cs:208`, loaded in `ShaderComponent.LoadEffect`), so the live explored-cells mask must be driven by the template-local fog system writing the sampler directly each frame (`shader.Effect.Parameters["FogMask"].SetValue(renderTarget)`) — the binder leaves uniforms it has no stored value for untouched (`Engine/ECS/Systems/ShaderParameterBinder.cs:107-145`). Render as an overlay sprite covering the map: `ShaderComponent` is consumed by the sprite render path, not the tile renderer.
- **Unit stats via database:** same D1 curation gap as doc 26 §4.

## 5. Human editor workflow showcased

Tilemap tool in Isometric mode (grid overlay + paint) → Database tool (unit stats) → script/system authoring → viewport verify.

## 6. Agent authoring workflow (MCP/CLI recipe)

1. `map_create` with `gridType: "Isometric"` → tile database + `map_ruleset_*` → paint via `map_tile_value_set`.
2. Units: `prefab_instantiate` per unit + `database.row.add` stats (dispatch, auto-saving) + `component_add` `PathfinderComponent`.
3. Turn system: `files_create_script` (System template) → `scripts_reload_types` → `lifecycle_add_system` → `scenegraph_validate`.
4. Verify: `simulation_play` + `viewport_screenshot`; `testrunner_run` assertions for turn order and path results.

## 7. Assets (CC0 — record in [30-licensing-and-credits.md](30-licensing-and-credits.md))

Kenney **isometric-miniature** series (download from kenney.nl; the local library has no iso pack) + `kenney_pixel-ui-pack` (turn HUD) · `kenney_kenney-fonts` · "400 Sounds Pack" · "Free Music Pack 1-50".

## 8. Done criteria

- Encounter is winnable; turn order and movement/pathing correct in iso (headless suite `Engine.Tests/IsoTacticsTemplateTests.cs`).
- Zero engine changes beyond §4 engine items; turn logic lives in `IsoTactics.Gameplay` only.
- Authored as project files and verified through the headless suite; `CREDITS.md` + `Licenses/` present (doc 30).

## 9. Implementation notes (2026-12-16)

### What landed

- `Templates/IsoTactics/` — `IsoTactics.sln`, `Source/IsoTactics.Desktop` (`Program.cs`, csproj), `Source/IsoTactics.Gameplay` (csproj compiling `Content/Assets/Scripts/*.cs`), `ProjectSettings/ProjectConfig.json`, `Content/ProjectManifest.db` (startup = only registered scene `SunderedBridge.scene`), `Content/GameplayInput.inputactions` (MoveX, MoveY, Confirm, Attack, Wait, Cancel, Restart), `CREDITS.md`, `Licenses/`.
- Content: `Content/Assets/Scenes/SunderedBridge.scene` + `SunderedBridge_SunderedBridgeMap.yaml` (11×9, `GridType: Isometric`, 20-tile terrain database `TerrainTiles.database`), `Databases/Units.database` (Warden, Ranger, Pyromancer, Raider, Hexbow, Brute), 161 scene entities (camera, fog/water shader overlays, 7 units, 13 Kenney Sketch Town props, 11 audio emitters, 126 HUD widgets + HUD canvas).
- Scripts (`Content/Assets/Scripts`): `UnitDataComponent`, `TacticalUnit`, `IsoGrid` (uses `MapGridMath` + `NavigationGrid` + engine `AStarPathfinder`), `TurnSystem` (registered via scene `Systems`), `FogOfWarSystem` (writes the `FogMask` sampler each frame), `TacticalHud`, `IsoTacticsRuntime`.
- Effects: `fog_of_war.fx` (FogMask sampler written directly by `FogOfWarSystem.Update`), `water_shimmer.fx`, optional `selection_pulse.fx` sample (legacy `Color`/`Strength` uniforms; not attached in `SunderedBridge.scene`).
- Art/audio: original CC0 generated isometric tileset, chibi unit sheet, portrait sheet, `fx_ring`, `water_glint`, UI panels/cards/HP-bar variants/buttons, Kenney Sketch Town prop crops, Kenney Future + Blocks fonts, 11 synthesized WAVs (`music_loop` + 10 SFX).
- HUD polish notes: TTF sprite fonts render with collapsed glyph advances in this pipeline, so `TacticalHud.TuneFonts` sets `SpriteFont.Spacing = 2` at runtime and labels are authored at 2.8× design TextSize; card/HP-bar state variants are separate UI textures toggled by the presenter because `UICanvasComponent`/`SpriteRenderSystem` pass `SpriteComponent.Colour` bytes into `Color(float,float,float)` (which expects 0..1), making runtime sprite tinting effectively white/clamped. Font strings are ASCII-only (no `·`/`—`) to stay inside the generated glyph atlas. Runtime portrait `SliceIndex` assignments are guarded by an inequality check (and covered by a steady-state `ContentLoadVersion` test): the setter re-arms the sprite load pass even for the same value, so unguarded per-frame writes caused continuous texture reload churn and striped sprite corruption.
- Map-overlay readability pass (final): **vibrant bloomed isometric outlines only** — `TurnSystem.Render` buffers diamond-edge strokes and draws each outline as two wide same-hue bloom halo passes plus one saturated core pass from a 1×1 pixel texture (no tile fills, no white highlight layer, no world-space `SelectionRing` entity): electric-cyan move-range outline along terrain edges (terrain-only, so it never wraps around squadmates), bright aqua path-region outline around the hovered route, **coral attack-range footprint** (radius = `AttackRangeMax`, built by `BuildAttackRangeRegion`) centered on the hovered reachable destination while selecting a move and on the active unit during `ChoosingAction`/`SelectingTarget`, hot coral-red tile outlines around valid attack targets in target mode, and one gold/teal/coral outline with a breathing bloom around the hovered cursor tile. The action-bar sub-prompt carries the legend (`Cyan = move range | Coral = attack range`). The enemy phase draws no overlay. `fx_ring.png` is unused by the scene and `selection_pulse.fx` stays as an optional effect sample. FogOfWarSystem samples live visibility from continuous logical coordinates at 160×160 with bilinear explored-cell blending, so fog edges are soft instead of per-cell staircases.

### Verification

- Headless suite: `Engine.Tests/IsoTacticsTemplateTests.cs` (13 tests) — manifest/input map, databases, iso map/colliders/bridge pathfinding, initiative order + iso cell anchors, move-range exclusions, path move + wait + enemy phase, keyboard confirm/action menu, mouse cell click + Wait button click, full auto-played winnable encounter + ENTER restart + end overlay, shader/overlay wiring, HUD live labels, camera layout, assets/fonts/audio/credits/licenses.
- `IsoTactics.Gameplay` + `IsoTactics.Desktop` build; content build via `DynamicBuilder`.

### Design notes / open items

- **Controls:** mouse hover/click (click a blue reachable tile to move, click the active unit or press Enter to open the action menu, 1/A Attack, 2/Space Wait, Tab/Q/E cycle targets, Esc/right-click cancel); keyboard cursor uses WASD/arrows in logical grid axes (`A/Left` = x−1, `D/Right` = x+1, `W/Up` = y−1, `S/Down` = y+1), so cursor cell highlights/paths remain exact in iso.
- **Round flow:** one activation per living unit per round in initiative order; when the queue empties, Round++ and the queue is rebuilt. Enemy AI is greedy/deterministic (lowest-HP reachable target, else nearest-player advance).
- **HUD layout:** fixed 1280×720 authored coordinates (matching manifest TargetWidth/TargetHeight); the UI canvas draws screen-space children at authored pixel positions, so resizing beyond 1280×720 will anchor HUD to top-left.
- **Fog feed:** uses a CPU-rasterized 96×96 visibility/explored texture pushed to `ShaderComponent.Effect` via `Parameters["FogMask"].SetValue` rather than a render target (same shader contract, works without extra SpriteBatch target churn); headless runs skip the GPU upload while still tracking `ExploredCellCount`.
- **Out of scope / future:** second encounter, mid-battle save, undo, counterattacks, deployment phase, per-weapon inventory, pack-by-MCP export artifact.

## See also

[../02-ecs.md](../02-ecs.md) · [../04-databases.md](../04-databases.md) · [../22-agent-mcp-tools.md](../22-agent-mcp-tools.md) · [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) · [../31-mcp-authoring-gaps-plan.md](../31-mcp-authoring-gaps-plan.md) · [26-topdown-rpg-template.md](26-topdown-rpg-template.md) · [28-card-roguelite-template.md](28-card-roguelite-template.md) · [29-doomlike-raycast-template.md](29-doomlike-raycast-template.md) · [30-licensing-and-credits.md](30-licensing-and-credits.md)
