# 25 — Platformer Template Plan

Status: **Implemented (slice complete, 2026-12-15).** Ships as `Templates/Platformer/` — a complete game project (manifest, scenes, databases, content) plus its `Platformer.Gameplay` script assembly, matching the desktop host's per-project boot contract (`Engine.Desktop.Host/DesktopGame.cs:46-162`, `DesktopLaunchOptions.cs:48-130`). Universal components go to `Engine/ECS`, never into the template.

## 1. Purpose

- **Showcase:** Aether physics + character controller, animation trees, tilemaps with autotile rulesets, shaders, 2D lighting, camera follow, input actions, prefabs, timelines, packaging.
- **Baseline:** starting point for any side-scroller.
- **Learning path:** every feature is authored with stock editor tools and the MCP/CLI agent surface ([../22-agent-mcp-tools.md](../22-agent-mcp-tools.md)) — the template is itself built through those workflows (build log = the demo).

## 2. Scope — vertical slice

- 3 short levels: (1) run/jump tutorial, (2) hazards + moving platforms + collectibles, (3) dark cave with a goal door (the goal marker is the door sprite + `GoalDoorScript`; lights authored but parked — see §9).
- Minimal flow: title card → levels → win/lose via scene activation. No save system (recorded as future work, out of slice scope).

## 3. Built-ins usage map

| Need | Built-in | Anchor |
|---|---|---|
| Player movement | `CharacterControllerComponent` + `CharacterControllerSystem` over Aether bodies | [../00-status-and-scope.md](../00-status-and-scope.md) §1 |
| Level geometry | square `Map` + `TileMapColliderSystem`; autotile via `.tilerules.yaml` (Dir4) | `Engine/Gameplay/TileMapColliderSystem.cs`; ruleset tools in doc 22 §6 |
| Animation | `AnimationComponent` (spritesheets) + `AnimTreeComponent` (state machine, per-cell GameEvents) | doc 22 §7 recipe |
| Shaders | `ShaderComponent` + `ShaderParameterBinder` (water shimmer, goal dissolve) | `Engine/ECS/Systems/ShaderParameterBinder.cs` |
| Lighting | `PointLight2D` / `AmbientLight2D` + `LightingSystem` (cave level) | `Engine/ECS/Components/` |
| Camera | `GameCameraComponent.FollowTarget` (entity-ref `property_set`, GUID) | M4 in [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) |
| Input | `InputActionComponent` + input tools; collect via GameEvent triples | doc 22 §8 |
| Reusable actors | `PrefabInstanceComponent` (enemy patrol, crates) | `Engine/ECS/Components/PrefabInstanceComponent.cs` |
| Juice & audio | `TimelineComponent`, `CurveComponent`; `song_*` / `mixer_*` tools | doc 22 §6 Audio |

## 4. Engine gaps & proposed additions

- **One-way (jump-through) platforms — LANDED (2026-12-15):** `OneWayPlatformComponent` (`Engine/ECS/Components/OneWayPlatformComponent.cs`) + a `ContactManager.PreSolve` filter hooked in `PhysicsSystem` (`Engine/ECS/Systems/PhysicsSystem.cs` `FilterOneWayContacts`/`HookOneWayFilter`); Aether `Edge` shape support verified in the actual package (2.2.0 MG fork — `Body.CreateEdge`, plus `Contact.Enabled` reset-on-touch semantics) via a standalone probe. Component works with any entity collider (Edge included); `PlatformNormal` defaults `(0,-1)` (Y grows downward). Tests: `Engine.Tests/OneWayPlatformTests.cs`. Contract in [../02-ecs.md](../02-ecs.md) §5.
- **`PathFollowerComponent` — LANDED (2026-12-15):** `Engine/ECS/Components/PathFollowerComponent.cs` (waypoints relative-to-start or absolute, `LoopMode {Once, Loop, PingPong}`, `MoveSpeed`, `PauseAtWaypoint`) + `PathFollowerSystem` (`Engine/ECS/Systems/PathFollowerSystem.cs`) registered directly after the pathfinding pair in `SystemsManager.cs`. Kinematic mover: writes `TransformComponent` (kinematic pathfinding contract — no Dynamic bodies); Static/Kinematic Aether bodies get the pose pushed pre-step. **Rider carry is push-up only** — a rising platform pushes the rider through contact resolution, but a horizontally moving platform imparts no velocity and slides out from under a standing player (§9 open item). Tests: `Engine.Tests/PathFollowerSystemTests.cs` + round trip in `TemplateGapComponentRoundTripTests.cs`. Inventory entry in [../02-ecs.md](../02-ecs.md) §4.
- **Agent-verification blockers to fix first (benefit every template):** M10 screenshot determinism, N1b content-cache invalidation, N4 spritesheet edit-mode render — all open P3s in [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md).
- **Shader authoring depth — D4 audit verdict: water shimmer COVERED, no new tooling** (audited + live-verified 2026-12-14, [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) §2 D4). There are no `shader.*` node commands — doc 22 §6's name is loose. The authoring surface is `files_create_script` (ShaderGraph seed, optional — a name-only save creates the file) plus dispatch-only `juicefx.save` / `juicefx.validate` / `shader.reloadEffects` / `shader.params.get|set` (`Editor.Backend/Shaders/JuiceFxCommands.cs:33-63`; save is gated on validation + a temp HLSL compile, `Editor.Backend/Shaders/JuiceFxShaderService.cs:159-214`). Node types live in `JuiceFxNodeRegistry.cs` (~40: time, sin/cos, lerp, smoothstep, step, uv scroll/rotate/polar/tilingOffset, sampleTexture, param.* uniforms, tint/posterize).
- **Water shimmer recipe (all via `t2d dispatch`):** `juicefx.save` with nodes `shader.time` → `shader.math.sin` → `shader.math.multiply` (b ← `shader.param.float` named `WaveAmp`) → `shader.vector.combine` (feed `r` only; `g` defaults 0, so `rg` is `(offset, 0)`) → `shader.uv.tilingOffset` (`offset` port; F2→F2 keeps `uv.y`) → `shader.spriteTexture` (`uv` port) → `shader.master` (`BaseColor`). Save returns `effectKey: "JuiceFX/<name>"` — set that via `property.set` `rawValue` on `ShaderComponent.EffectPath`, then `shader.reloadEffects` + content build. Gotcha: `vector.combine` scalar ports take `.x` of any vector feed (no `uv.y` swizzle exists), so never feed `combine.rg` straight into `spriteTexture.uv` — go through `tilingOffset`. Per-component values via `shader.params.set` store correctly (the JsonElement coercion bug was fixed 2026-12-14, [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) §2 D4).

## 5. Human editor workflow showcased

Sprite-editor slicing → AnimTree tool → Tilemap tool + tile paint + ruleset panel → shader graph → Input tool → viewport Play/Stop snapshot ([../00-status-and-scope.md](../00-status-and-scope.md) §2) → Build packaging.

## 6. Agent authoring workflow (MCP/CLI recipe)

1. `project_create` (+ `ai.setup`) → `files_import` pack PNGs → `spritesheet_save`.
2. Tile database + map wiring per doc 22 §6 order: `database.*` rows via `t2d_dispatch` (auto-save, M6) → `map.tileset.set` / `map.database.set` → `map_tile_type_set` → `map_tile_value_set` → `map_ruleset_*` autotile.
3. Player entity: `component_types_list` → `component_add` → `property_describe`/`property_set` (mind `ScriptComponent._isActive = false` and `TransformComponent` scale-4 defaults, doc 22 §10).
4. `animtree_save` + `animtree_validate` → camera `FollowTarget` → `input_action_*` / `input_binding_add` → `gameevent_set` + `scenegraph_validate`; `scripts_reload_types` after every `files_create_script`.
5. `build_jobs_start` (content) → `simulation_play` → `viewport_screenshot` verify loop (doc 22 §9) → `simulation_stop`.
6. `build_jobs_start` (package) as the shipping check.

## 7. Assets (CC0 — record in [30-licensing-and-credits.md](30-licensing-and-credits.md) at import)

Imported in this slice (all verified CC0, see `Templates/Platformer/CREDITS.md`): `kenney_pixel-platformer` (tiles + character + props) · `kenney_pixel-ui-pack` (title/HUD) · `kenney_input-prompts-pixel-1-bit` (controls card). Not yet imported (future work): `kenney_kenney-fonts`, "400 Sounds Pack" (Chequered Ink) SFX, "Free Music Pack 1-50" (Clement Panchout) music. All from `D:\GameDevelopment\MyAssets\free assets\`.

## 8. Done criteria

- 3 levels playable end-to-end (keyboard + gamepad bindings).
- No engine-coupled editor code; template code lives only in `Platformer.Gameplay` scripts.
- Authored and verified through MCP tools only; packaged via the editor Build tool.
- `CREDITS.md` present in the template project (doc 30).

## 9. Implementation notes (2026-12-15 resume session)

### What landed

- **All three levels authored and verified** (scripted headless suite `Engine.Tests/PlatformerTemplateTests.cs`, 21 tests green, all three scenes): tile colliders + pits, spawn/land/stand, input-driven movement (Move/Jump/Start with keyboard+gamepad bindings), slime patrol via `PathFollowerComponent`, goal door → win, pit/water death → lose, coin census, one-way platforms (land-on-top **and** pass-through-from-below), water hazard zones, moving platforms (horizontal patrol + vertical elevator push-up), camera follow (`GameCameraComponent` Zoom 2 + `FollowTarget`, added in the resume session — the previous session left the Camera entity bare).
- **`build_jobs_start` (package, desktopgl) succeeded twice** — self-contained build at `Templates/Platformer/Build/desktopgl/Platformer.Desktop.exe`.
- `CREDITS.md` added (doc 30 §3 rows verified against the pack folders' `License.txt` — all CC0).
- Startup scene = `Level1` (the manifest's `Main.scene` stays registered as an empty base scene; the title/win/lose flow runs as in-level overlay cards because the engine has no gameplay-reachable scene switch).

### Fixes to the previous session's work (this session)

- **Scene transforms were inverted**: every entity's position lived in `XOffset/YOffset` (LocalPosition) with `X/Y = 0`, so physics bodies spawned at world (0,0). Rewrote all Level1 transforms to the editor-save convention (`X/Y` = position, offsets 0).
- **`PlatformerPlayerScript.UpdateGroundState` flipped the manifold normal the wrong way** (grounding never became true); the flip must apply when the player body is fixtureA.
- **Player collider friction 0.2 → 0**: the controller drives velocity straight into the ground (gravity keeps `VelocityY` at max fall), so ground friction ate ~90% of walk speed. Velocity-driven characters need frictionless colliders.
- **Slime patrol**: `SlimePatrolScript` existed but was never wired into the scene; patrol routes are now authored directly as `PathFollowerComponent.Waypoints` in the scene YAML (list-of-`{X,Y}` round-trips). `SlimePatrol.cs` deleted.
- **`DangerZone.cs`** had a never-assigned `_playerScript` field (dead fallback path) — cleaned up.
- **Test harness**: the suite used static `SceneSerializer.LoadScene`, which returns an *unregistered* scene — `GameHost.RunFrames` was ticking the manifest's empty startup scene while the tests inspected an orphan. Now uses `host.LoadScene(path, database)` plus a headless `AnimationSystem.SheetResolver` (spritesheet parse + PNG-header `ConfigureGrid`) because no `ContentManager` exists under `NullFrameRenderer`.

### Review fixes (2026-12-15 follow-up)

- **Level1 camera follow added**: the Camera entity now carries the same `GameCameraComponent` (`IsPrimary`, Zoom 2, `FollowTarget` → Player GUID) as Level2/3, authored directly in the scene YAML; a `EveryLevelCameraFollowsThePlayer` theory asserts the resolved follow target on all three scenes.
- **Reproducible test fixture**: `PlatformerTemplateTests` builds the gitignored `Platformer.Gameplay.dll` itself (one guarded `dotnet build` when the DLL is missing or older than any template script; a build failure surfaces as one clear message), and `scripts/build.ps1` now includes the csproj in its build list.

### Verification lessons (see also the runbook "Bulk data & editor lifecycle")

- The editor **auto-saves the active scene over direct file edits** on `scene.reload`/`simulation.stop`/activate. After editing scene YAML on disk: `project.close` → edit → `project.open`. (Reload with the scene active re-saved the stale in-memory copy.)
- The content builder's cache does **not** invalidate for out-of-editor edits (backlog N1b) — delete `Content/Assets/obj/Content/cache.yaml` before a content build after direct edits, or the Bin keeps serving stale assets.

### Open items

- [x] **2D lighting composite rendered black whenever light components existed in a scene** — fixed 2026-12-15, engine-side. Root cause (MonoGame DesktopGL discard semantics, two stacked parts): `GraphicsDevice.ApplyRenderTargets` clears whatever target it re-binds when its `RenderTargetUsage` is `DiscardContents` (the default) — (a) the pass's mid-frame `SetRenderTarget(null)` erased the host back buffer before the composite (fatal on hosts that don't opt out, e.g. the desktop play host — both hosts now opt out via `PreparingDeviceSettings`), and (b) the engine-owned lightmap target was itself cleared on every re-bind, so the static-light reuse path (no re-accumulation) composited a blank black lightmap — the live editor black (`FrontendGame` already opted its back buffer out, so only (b) was visible there; full-white ambient ×3 still black, matching). Fix: `LightingSystem` opts the host back buffer into `PreserveContents` for the pass (`LightingSystem.cs:422-435`), creates both lighting targets with `PreserveContents` (`LightingSystem.cs:1983-2009`), and releases the targets when the scene's last light disappears so `LightMapTexture` observes null and `EngineLightMap` effect sprites fall back to the white fully-lit bind (`LightingSystem.cs:396-418`); behavior with no lights unchanged (the pass early-returns before touching targets). Tests: `Engine.Tests/LightingCompositeRenderTests.cs` (5 headless back-buffer readback tests; run `dotnet test Engine.Tests`). Live before/after captures of the same static-light scratch scene (black → lit) are in the fix session's scratch folder; the Level3 generator's `Emit-Ambient`/`Emit-PointLight` blocks and authored light fixtures are documented in the t25-resume session scratch for re-applying real cave lighting.
- **Moving platforms cannot carry riders horizontally**: `PathFollowerSystem` writes transforms and `PhysicsSystem` teleports Static bodies, which imparts no platform velocity — a rising platform *pushes* the rider up (contact carry works, verified), but a horizontally moving platform slides out from under a standing player. Gaps/chasms are therefore sized jumpable (≤ 4 tiles) and the horizontal movers are timing bonuses. Engine-side (not template) work: impart platform velocity to kinematic/static movers.
- [x] **Editor-viewport artifact: all-black frames with lights** — same root cause as the composite item above (the composite multiplying a cleared lightmap/black back buffer over the drawn frame), fixed by the same change; the screen-center-anchored dark quadrant variant has not recurred in post-fix screenshots — reopen separately only if it reappears with lights absent.
- Title→level chaining (real scene switching + a save system) remains future work (§2 out-of-scope note); audio/fonts packs remain unimported (§7 future work).

## See also

[../00-status-and-scope.md](../00-status-and-scope.md) · [../02-ecs.md](../02-ecs.md) · [../04-databases.md](../04-databases.md) · [../09-build-and-content.md](../09-build-and-content.md) · [../22-agent-mcp-tools.md](../22-agent-mcp-tools.md) · [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) · [../31-mcp-authoring-gaps-plan.md](../31-mcp-authoring-gaps-plan.md) · [26-topdown-rpg-template.md](26-topdown-rpg-template.md) · [27-isometric-tactical-template.md](27-isometric-tactical-template.md) · [28-card-roguelite-template.md](28-card-roguelite-template.md) · [29-doomlike-raycast-template.md](29-doomlike-raycast-template.md) · [30-licensing-and-credits.md](30-licensing-and-credits.md)
