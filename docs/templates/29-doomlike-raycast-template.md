# 29 — Doom-like Raycast Template Plan

Status: **Implemented (slice complete, 1 level, 2026-12-16)** — the engine lift of §3 **LANDED 2026-12-15** (raycast render path in `Engine/ECS`, tested headless); the playable template (`Templates/Doomlike/` + `Doomlike.Gameplay`) is in place with one level, 3 enemy behaviors, a hitscan blaster, pickups, an exit switch, readable HUD, and CC0 assets/credits. Ships per the packaging rules in [25-platformer-template.md](25-platformer-template.md) §1.

## 1. Purpose

- **Showcase:** a raycast 2.5D renderer (Wolfenstein/Doom-style) built as an engine render path — proving the 2D engine's extensibility without breaking the 2D-only scope rule (the world is a 2D tilemap rendered in columns; there is no 3D scene graph).
- **Baseline:** starting point for raycast shooters; also a stress test of tilemap-as-world-data, databases (walls/enemies), input (mouse-look), and atmosphere (depth shading, audio).

## 2. Scope — vertical slice

- 1 maze level (24x24, `Level1`); 1 hitscan weapon (blaster with a visible plasma-bolt projectile visual); 3 enemy types (melee chaser, ranged fireball thrower, tank); health/ammo pickups; exit switch; mouse-look + WASD/arrows/gamepad; no jumping/crouching, no save.
- **Implementation notes:** `Content/Assets/Scripts` (`DoomRuntimeUtil`, `DoomPlayer`, `DoomEnemy`, `DoomProjectile`, `DoomPickup`, `DoomExit`, `DoomHud`) compiled into `Doomlike.Gameplay`; square map `Content/Assets/Scenes/Level1_Map.yaml` rendered through `RaycastRenderSystem`; wall materials in the `doom_walls` atlas (brick/stone/metal) and billboards in `doom_sprites` (imp/cultist/brute/medkit/ammo/exit_switch/fireball/player_shot); ranged cultists spawn runtime fireball billboards (`DoomProjectile`) that travel until hitting the player, a wall, or lifetime expiry, and player hitscan shots spawn a friendly `player_shot` plasma bolt that flies to the hitscan impact point (no hit-message popup; enemies flash white and squash/spring via a billboard scale tween on hits, with a short attack puff and idle breathing — tween shapes are Curve-tool assets under `Content/Assets/Curves/` (`enemy_hit_wobble`, `enemy_attack_pulse`, `enemy_idle_breath`) driven by engine `CurveTweenComponent`s — hit wobble on the enemy entity, Once attack pulse and looping idle breath on child tween entities — with `DoomEnemy` reading each sampled `Value` and applying its scale amplitudes); screen-space `HUDCanvas` uses `ui_panel`, `ui_accent`, `crosshair`, `weapon_blaster`, and `Kenney Future`, and `DoomHud` rescales the 1280x720 layout to the live game viewport; original synthesized CC0 WAVs for all SFX and the engine drone (see `Templates/Doomlike/CREDITS.md`). Both `FrontendViewportRenderer` (editor play) and `MonoGameFrameRenderer` (desktop host) force an identity world matrix while `RaycastRenderOverrideActive` is true so the viewport-pixel raycast frame is not shifted by the editor/scene camera matrix.

## 3. Engine additions required (new, core)

| Addition | Home | Notes |
|---|---|---|
| **`RaycastRenderSystem`** — **LANDED 2026-12-15** | `Engine/ECS/Systems/RaycastRenderSystem.cs` | Column caster over the square `Map`, play-mode only (`Manual` policy, `UsedInEditor = false`, self-gated on `Context.PlayState`). Wall hit reuses the collider solid source `Map.IsCellColliderSolid` (`Map.cs:916`); distance-based shading + darker side-facing walls. **Narrowing vs. plan:** `TileDataComponent` has no `SpritePath` — wall texture per cell is the map's own `TileSetPath` tileset sampled at the hit cell's tile source rect (`TileDisplayResolver.TryResolveBaseTile`/`SourceRect`, same resolution the flat tile pass draws; ruleset-aware). Sheet-bound maps (`.sprsheet` without `TileSetPath`) fall back to the normal 2D view. Render math is headless-testable (`CastRay`/`CastColumns`/`ProjectBillboard`, `RaycastRenderSystemTests.cs`). |
| **Billboard sprite pass** — **LANDED 2026-12-15** | same system | Hooked `SpriteComponent` entities (read via `spriteRenderSystem.HookedSprites`, the `LightingSystem` precedent) projected per-column with a depth test against the wall depth buffer, drawn far→near. Enemies/pickups are ordinary entities — reuse A* pathfinding, `PhysicsBodyComponent` collision on the square map (already supported). |
| **Raycast camera mode** — **LANDED 2026-12-15** | `RaycastViewComponent` (new, `Engine/ECS/Components/RaycastViewComponent.cs`) | FOV/projection params (`FovDegrees` default 66, `ViewDistance` px, `ResolutionScale` strip width, `DistanceShading`) + `ViewYawRadians` facing; mouse-look scripts write the yaw. Eye = `GameScene.ActiveCamera.Position` (CameraSystem-driven) with transform+offset fallback — the camera system is NOT forked. |
| Depth fog / shading params | `ShaderParameterBinder` | Not needed for the vertical slice — shading is a scalar tint per strip/slice (`DistanceShading` on the view component); revisit only if the template wants per-pixel fog or shader effects. |

**Frame takeover (the risky part, kept minimal and conditional):** `SystemsManager.RaycastRenderOverrideActive` (`SystemsManager.cs:78-80`) is true only while playing AND an enabled `RaycastViewComponent` exists AND a textured square map resolves. When it is, `GameScene.Render` skips the tile pass (`GameScene.cs:392-404`) and `SystemsManager.Render` skips the `SpriteRenderSystem`/`LightingSystem` composite (`SystemsManager.cs:411-461`) so the raycast strips don't stack on the flat 2D passes; sprite content loading still runs so billboard textures stay resident. Edit mode is untouched (standard 2D viewport, doc 29 §8). See [../02-ecs.md](../02-ecs.md) §5 for the updated frame sequence. During that override the flat sprite pass is skipped, so the sprite pass's per-effect lightmap grouping (`EngineLightMap` sampling) does not apply to billboard sprites in raycast mode — a mode property, not a lighting regression.

**Template recipe:** add `RaycastViewComponent` to the player entity (`DoomPlayer` writes `ViewYawRadians` each frame from mouse delta / turn input), paint walls with `hasCollider` tile rows — the raycast hits exactly what colliders hit. The shipped template deliberately omits `GameCameraComponent` so `ResolveEye` takes the view entity's transform fallback and the desktop host draws the raycast strips in identity pixel space (a camera view matrix would translate/scale the column strip output). `ResolutionScale < 1` trades fidelity for fill-rate on large viewports.

Reuse as-is: `TileMapColliderSystem` (square — this template is deliberately square-grid), `PathfinderComponent` enemy chase, `AudioComponent`, tile database + ruleset workflows, input actions.

## 4. Gaps & verification notes

- **Mouse-look input — VERIFIED, no engine change (2026-12-15):** `InputManager` already exposes `MouseDelta` (`InputManager.cs:122`, updated per update at `:223`) and axis actions consume it with per-action `Sensitivity` (`InputManager.cs:178`) — an `InputActionComponent` axis action bound to the mouse covers mouse-look; no input-system extension needed.
- **Audio positioning — VERIFIED, no engine change (2026-12-15):** `AudioComponent` already pans and distance-attenuates against the scene's first enabled `AudioListenerComponent` when its positional flag is on — implemented in `AudioSystem.ResolveListener`/`ApplySpatial` (`Engine/ECS/Systems/AudioSystem.cs:695-723`); no minimal pan fallback required.
- **M10 screenshot determinism is critical here** — headless coverage lives in `Engine.Tests/DoomlikeTemplateTests.cs` (scene/raycast wiring, movement/look, hitscan, 3 enemy behaviors, pickups, exit/victory/death/restart, HUD, assets/credits) and the shipped frame was verified with a standalone DesktopGL launch/capture after a clean content build (28 assets, 0 failures).
- **N4 (spritesheet edit-mode render) is irrelevant** in the raycast view (play-only rendering); document the edit-mode grid view instead of fixing it for this template.
- Map authoring is the showcase: levels are literally tilemaps — `map_create` + tile database + `map_tile_value_set` build the entire world.

## 5. Human editor workflow showcased

Tilemap tool as level editor (square, autotile walls) → Database tool (wall/enemy/pickup rows) → Input tool (WASD + mouse) → song/mixer → viewport play.

## 6. Agent authoring workflow (MCP/CLI recipe)

1. `map_create` (Square) → wall/pickup tile databases → paint mazes via `map_tile_value_set` + ruleset autotile.
2. Enemies/pickups: `prefab_instantiate` + `component_add` (`SpriteComponent`, `PathfinderComponent`, `PhysicsBodyComponent`).
3. Weapon: `InputActionComponent` + GameEvent to a `files_create_script` hitscan script (`scripts_reload_types`).
4. Raycast camera component wiring (mode + FOV via `property_set`).
5. Verify: `simulation_play` + `viewport_screenshot` per corridor/hall states; `testrunner_run` for hitscan damage and enemy pathing.

## 7. Assets (CC0 — record in [30-licensing-and-credits.md](30-licensing-and-credits.md))

`kenney_tiny-dungeon` (wall material atlas and enemy/pickup/exit billboards) · `kenney_kenney-fonts` (`Kenney Future.ttf`) · template-authored original CC0 art (`ui_panel.png`, `crosshair.png`, `weapon_blaster.png`) and synthesized CC0 audio (`Content/Assets/Audio/*.wav`). Local root: `D:\GameDevelopment\MyAssets\free assets\`.

## 8. Done criteria

- The level is completable; 3 enemy behaviors distinct; depth shading visible.
- The raycast path ships in `Engine/ECS` (universal render mode), with zero template-local rendering code.
- Edit mode remains the normal 2D viewport; play mode is the raycast view.
- Verified by `Engine.Tests/DoomlikeTemplateTests.cs` (11 tests), a clean DesktopGL content build, and a standalone DesktopGL launch/capture; `CREDITS.md` present (doc 30).

## See also

[../02-ecs.md](../02-ecs.md) · [../09-build-and-content.md](../09-build-and-content.md) · [../22-agent-mcp-tools.md](../22-agent-mcp-tools.md) · [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) · [../31-mcp-authoring-gaps-plan.md](../31-mcp-authoring-gaps-plan.md) · [25-platformer-template.md](25-platformer-template.md) · [26-topdown-rpg-template.md](26-topdown-rpg-template.md) · [27-isometric-tactical-template.md](27-isometric-tactical-template.md) · [28-card-roguelite-template.md](28-card-roguelite-template.md) · [30-licensing-and-credits.md](30-licensing-and-credits.md)
