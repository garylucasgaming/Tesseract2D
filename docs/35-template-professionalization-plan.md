# 35 — Template Professionalization Plan

**Status:** Plan only — no code, scenes, or assets have been changed.
**Created:** 2026-12-16
**Scope:** Engineering, UI, runtime, input, state, performance, template-specific correctness, repository hygiene, and verification fixes identified during the template review.
**Companion document:** [34-template-asset-upgrade-plan.md](34-template-asset-upgrade-plan.md)

This document is the engineering half of the template improvement work. It should be sequenced independently from the visual asset work, though several template migrations depend on these fixes landing first.

## 1. Guiding rules

1. Fix shared engine contracts before adding new widgets or migrating art.
2. Prefer completing existing engine facilities over duplicating them in templates.
3. Keep genre logic in templates; only universal, multi-consumer primitives belong in the engine.
4. Do not tune gameplay to match assets; instead preserve collision, navigation, and timing contracts.
5. Tests must assert behavior, not merely the presence of configuration.
6. Do not add broad FSM, inventory, turn-system, cooldown, navigation-agent, card, or RTS frameworks to the engine.

## 2. P0 blockers

These should be addressed before or alongside visual asset migration.

### 2.1 Script delta time

`ScriptComponentSystem.Update` receives `deltaTime` but discards it when calling parameterless script updates:

- `Engine/ECS/Systems/ScriptComponentSystem.cs:37-74`
- `Engine/ECS/Components/ScriptComponent.cs:44-49`

Templates consequently hardcode `1f / 60f`, causing frame-rate-dependent gameplay.

**Plan:**

- Add a backward-compatible script frame-time delivery path.
- Migrate all scripts away from hardcoded frame assumptions.
- Add behavioral equivalence tests at 30, 60, 120, and 144 Hz.

**Confirmed consumers:**

- TopDownRpg cooldowns/projectiles: `Templates/TopDownRpg/Content/Assets/Scripts/HeroController.cs:45,212-227`, `SpellProjectile.cs:31,85-86`.
- Platformer coyote time/jump buffering: `Templates/Platformer/Content/Assets/Scripts/PlatformerPlayer.cs:38-40,126-143`.
- Doomlike movement/projectiles: `Templates/Doomlike/Content/Assets/Scripts/DoomPlayer.cs:38,84-137`, `DoomProjectile.cs:34,164-222`.
- Survival crafting/day-night/movement: `Templates/Survival/Content/Assets/Scripts/Crafter.cs:28,147-159`, `DayNightCycle.cs:29,51-60`.
- CardRoguelite sequencing: `Templates/CardRoguelite/Content/Assets/Scripts/CardRogueliteGame.cs:25,302-312`.
- RTS combat/production/waves/camera: `Templates/Rts/Content/Assets/Scripts/UnitController.cs:307-355`, `Producer.cs:295-305`, `WaveDirector.cs:66-85`.
- IsoTactics floating combat text: `Templates/IsoTactics/Content/Assets/Scripts/TacticalHud.cs:537-570`.

### 2.2 Sprite color conversion

Both world and UI renderers currently pass byte-backed colors into a normalized float constructor:

- `Engine/ECS/Systems/SpriteRenderSystem.cs:249-250`
- `Engine/ECS/Components/UI/UICanvasComponent.cs:320-322`
- `Engine/ECS/Components/SpriteComponent.cs:183-198`

Values such as `(255,118,105)` therefore saturate instead of producing the authored tint.

**Plan:**

- Retain the serialized 0–255 color contract.
- Centralize conversion in both renderers.
- Migrate templates that adopted normalized 0–1 workarounds to the corrected contract.
- Add pixel/color render assertions rather than checking only that entities exist.

### 2.3 Survival music licensing

`Templates/Survival/CREDITS.md:3` claims the template ships only CC0 assets, and `:17` classifies the Clement Panchout music as CC0. The local provenance note also describes the packs as CC0-compatible despite having no bundled license:

- `Templates/Survival/Licenses/audio-packs_CC0.txt:3-8`
- `Templates/Survival/Licenses/audio-packs_CC0.txt:22-29`

**Publisher reality:**

- Chequered Ink's current SFX page explicitly lists CC0; retain the SFX but ship official source/license evidence.
- Clement Panchout's current Free Music Pack is CC BY 4.0, not CC0.

**Plan:**

- Replace the Survival music with template-authored CC0 audio or verified free-CC0 music.
- Correct the CC0-only claims if any CC BY asset is retained.
- Record source URL, license version, retrieval date, archive hash, and exact file mapping.

### 2.4 Platformer duplicate AssetID

`stoneTile` and `stoneFillTile` share one AssetID, so one row overwrites the other during import:

- `Templates/Platformer/Content/Assets/Databases/PlatformerTiles.database:20-33`
- `Engine/Serialization/DatabaseSerializer.cs:288-311`

**Plan:**

- Assign a unique GUID.
- Add unique, nonempty AssetID validation across every template database.

### 2.5 UI pointer routing

Survival's world movement consumes every left click even when the click lands on UI:

- `Templates/Survival/Content/Assets/Scripts/ClickMoveController.cs:57-60,135-149`
- `Engine/ECS/Systems/UIInputSystem.cs:123-130`

**Plan:**

- Add UI pointer capture/hit-test routing.
- Ensure world input systems receive only unconsumed pointer events.
- Add UI-click-versus-world-order tests.

## 3. Shared UI foundation

### 3.1 Visibility and button behavior

`UICanvasComponent.Render` draws collected children without honoring `UIElementComponent.IsActive` or `isEnabled`:

- `Engine/ECS/Components/UI/UICanvasComponent.cs:294-375`
- `Engine/ECS/Systems/UIInputSystem.cs:71-92`

This forces CardRoguelite to hide screens using scale zero:

- `Templates/CardRoguelite/Content/Assets/Scripts/RogueliteUi.cs:142-172`

`ButtonComponent` exposes base/hover/clicked sprites and colors, but the engine does not consume them:

- `Engine/ECS/Components/UI/ButtonComponent.cs:30-73`

**Plan:**

- Reconcile render/input visibility, active, enabled, and ancestor-state semantics.
- Replace scale-zero workarounds.
- Implement button visual states, disabled state, and focus/submit semantics.
- Migrate custom button presenters to the corrected built-in path.

### 3.2 Responsive canvas, layout, and nine-slice

Current engine has hard-coded scaling assumptions and unfinished layouts:

- Canvas dimensions use viewport/4: `Engine/ECS/Components/UI/UICanvasComponent.cs:284-289`.
- Text scaling assumes base size 48: `Engine/ECS/Components/UI/UICanvasComponent.cs:358-361`.
- Flow/Grid layouts are unimplemented: `Engine/ECS/Systems/UILayoutSystem.cs:80-89`.
- IsoTactics remains top-left anchored outside authored resolution: `docs/templates/27-isometric-tactical-template.md:79`.
- Doomlike already handles HUD rescaling: `Templates/Doomlike/Content/Assets/Scripts/DoomHud.cs:25-26`.

**Plan:**

- Add reference resolution, aspect handling, anchors/pivots, and safe-area support.
- Preserve an integer/pixel-perfect option for pixel-art templates.
- Complete Grid and Flow layouts.
- Add nine-slice rendering to the existing sprite/image path rather than creating a parallel UI renderer.
- Re-test CardRoguelite, IsoTactics, RTS, Survival, and Platformer at multiple resolutions/aspect ratios.

### 3.3 Font and text correctness

- Apply font spacing/metrics when fonts load, not by walking hierarchy every frame.
- Add label wrapping and maximum-width behavior.
- Prevent missing glyphs from blanking the viewport.
- Cache stable label references.
- Replace CardRoguelite's per-frame font traversal: `Templates/CardRoguelite/Content/Assets/Scripts/RogueliteUi.cs:31-54`.

### 3.4 Input focus and navigation

Current UI input is mouse hover/click only.

**Plan:**

- Add ordered/directional focus navigation.
- Support Submit/Cancel through action maps.
- Support keyboard and gamepad focus with visible focus states.
- Synchronize mouse-to-focus transitions.
- Validate real gamepad-driven critical paths and persisted rebinding.

### 3.5 Standard widgets

After the UI foundation:

- `UIProgressBarComponent` for health, mana, XP, build/craft progress, and combat gauges.
- Focus-aware slider and toggle components for options.
- Scroll view for survival inventories/tech and larger card collections.

Keep presentation-only components decoupled from gameplay health/stats classes.

## 4. Shared gameplay/runtime primitives

### 4.1 Unified data binding

TopDownRpg and RTS duplicate a row-slot concept while the engine component remains more limited:

- `Templates/TopDownRpg/Content/Assets/Scripts/DataRowSlotComponent.cs:17-102`
- `Templates/Rts/Content/Assets/Scripts/RtsDataComponents.cs:108-148`
- `Engine/ECS/Components/DataLinkComponent.cs:11-37`

**Plan:**

- Upgrade `DataLinkComponent` or introduce a single engine row-binding API.
- Support editable row ID/name binding, typed retrieval, runtime row switching, change notification, and cache invalidation.
- Migrate duplicated template row slots.

### 4.2 Grid footprint occupancy

RTS and Survival both need footprint registration, tile snapshot/restore, and `Map.Version` invalidation.

Confirmed issues:

- RTS completed/pre-placed buildings do not register footprints: `Templates/Rts/Content/Assets/Scripts/Producer.cs:84-114`.
- Destroyed buildings can leave invisible collider tiles: `Producer.cs:315-333`.
- Crystal depletion restores hardcoded dirt: `Templates/Rts/Content/Assets/Scripts/CrystalNode.cs:86-99`.

**Plan:**

- Add genre-neutral `GridFootprintOccupancyComponent/System`.
- Register/unregister footprints.
- Snapshot and restore original tile data.
- Increment `Map.Version`.
- Test construction, destruction, depletion, and reload.

### 4.3 Minimal health

Health-like state appears across TopDownRpg, Doomlike, Survival, RTS, IsoTactics, and CardRoguelite.

**Plan:**

- Add a minimal `HealthComponent` with current/max, damage/heal, clamping, and death notification.
- Keep armor, elements, shields, status effects, respawn, and victory rules template-local.
- Pilot in two templates before migrating all consumers.

### 4.4 Trigger volume

Reusable for Platformer pickups/goals, RPG interactions, Doom pickups, and similar one-shot/filtered events.

**Plan:**

- `TriggerVolumeComponent/System` with filtered enter/stay/exit events and one-shot semantics.
- Use deferred disable to avoid reentrancy.

### 4.5 Lifetime

Useful for projectiles, combat FX, floating text, and decals.

**Plan:**

- Add `LifetimeComponent` and deferred expiry system.
- Treat pooling as a later optimization after profiling.

### 4.6 Shared fog mask

RTS and IsoTactics provide two real implementations:

- `Templates/IsoTactics/Content/Assets/Scripts/FogOfWarSystem.cs:20-29,117-228`
- `Templates/Rts/Content/Assets/Scripts/FogMaskFeed.cs:17-35,57-83,98-168`

A shared mask system is a reasonable later candidate, but it should come after timing, input, UI, occupancy, and health work. Team/vision policy must remain injectable, not genre-specific.

## 5. Session-safe state

Process-wide statics currently leak between hosts and sessions:

- TopDownRpg: `Templates/TopDownRpg/Content/Assets/Scripts/RpgRunState.cs:9-33`
- RTS: `Templates/Rts/Content/Assets/Scripts/RtsRuntimeUtil.cs:27-63`
- IsoTactics: `Templates/IsoTactics/Content/Assets/Scripts/IsoTacticsRuntime.cs:16-22`

**Plan:**

- RTS transient match state becomes scene-owned.
- IsoTactics uses `SystemsManager.GetSystem<T>()` instead of a static bridge: `Engine/ECS/Managers/SystemsManager.cs:707-719`.
- TopDownRpg cross-scene run state becomes session-owned, using `SessionGlobals.GlobalState` and `GlobalStateSerializer` where appropriate.
- Add two-host state-isolation tests.

## 6. Per-template fixes

### 6.1 TopDownRpg

- Invert gamepad vertical input: `Templates/TopDownRpg/Content/GameplayInput.inputactions:37-58`, `Engine/Runtime/InputActionMap.cs:306-330`.
- Zero player motor velocity when dialogue opens and restore prior enabled state on exit: `Templates/TopDownRpg/Content/Assets/Scripts/DialogueBox.cs:289-313`, `Engine/ECS/Systems/PlayerControllerSystem.cs:47-62`, `CharacterControllerSystem.cs:63-73`.
- Add melee/spell occlusion and swept projectile collision: `HeroController.cs:434-469`, `SpellProjectile.cs:85-115`.
- Replace static run state with session-owned state.
- Cache dialogue/interaction/HUD presenter references instead of repeated scene scans.
- Replace runtime-composed spells with authored projectile prefabs.

### 6.2 Platformer

- Fix duplicate tile AssetID.
- Fix horizontal moving-platform rider carry in the physics/path-follower layer.
- Make level transition delay configurable and keep final completion screen until explicit confirmation: `Templates/Platformer/Content/Assets/Scripts/LevelFlow.cs:156-162`.
- Replace absolute machine paths in `ProjectSettings/ProjectConfig.json` during template instantiation.
- Remove tracked build artifacts and scene backups.

### 6.3 Doomlike

- Replace per-enemy per-frame BFS fallback with existing `PathfinderComponent`/`NavigationGrid` and request budgeting: `Templates/Doomlike/Content/Assets/Scripts/DoomRuntimeUtil.cs:283-348`, `DoomEnemy.cs:240-255`.
- Generate prompts from active bindings rather than hardcoded `[E]`/keyboard text.
- Attach spatial audio to actors/projectiles instead of fixed global sound entities.
- Add sensitivity, FOV, and audio settings using existing input/mixer systems.
- Add focus-loss/menu behavior.
- Cache hot entity/enemy/projectile lookups before profiling pooling.

### 6.4 Survival

Survival needs a scope-honesty pass, not more content.

- Correct music license and provenance.
- Resolve conflicting gamepad bindings in `Content/GameplayInput.inputactions`.
- Add UI pointer capture/routing.
- Make purchased MoveSpeed affect effective movement: `StatsController.cs:171-178`, `ClickMoveController.cs:22,218-220`.
- Implement or remove/mark inert features:
  - `FoodValue`, `Durability`, `MaxStack`
  - `BuildSeconds`
  - StorageCrate
  - Character tech modifiers
- Add explicit death/penalty/respawn rules.
- Let raiders damage buildings so building HP matters.
- Reduce closed-panel HUD scanning: `SurvivalHud.cs:102-126,480-503,569-634`.
- Improve inventory/tech UI after shared input focus lands.

### 6.5 CardRoguelite

- Fix eight-card hand clipping by calculating fan spacing from viewport/card count/margins: `Templates/CardRoguelite/Content/Assets/Scripts/CardView.cs:21-26,62-67`.
- Add an eight-card layout regression.
- Clear pending drop/reward state on `StartNewRun`: `CardRogueliteGame.cs:212-225,347-359,450-476`.
- Replace scale-zero screen visibility.
- Cache card/label/entity references.
- Avoid rebuilding the entire hand after every card; only pool/update views after profiling.
- Add keyboard/gamepad focus navigation.

### 6.6 RTS

- Add reusable footprint occupancy for buildings/resources.
- Restore original tile data on destruction/depletion.
- Validate prefab/spawn destination before committing resources/queue entries: `BuildPlacer.cs:267-288`, `Producer.cs:187-205`.
- Fix minimap marker cap and stale terrain: `MinimapController.cs:20-27,58-65,153-161,222-225`.
- Resolve `S` camera/Stop conflict.
- Make Q/E zoom edge-triggered or rate-based.
- Drive selection/orders through action maps rather than raw mouse buttons.
- Route `PlaySfx` through actor audio components and honor `volumeScale`: `RtsRuntimeUtil.cs:320-327`.
- Replace static match state with scene-owned state.
- Keep avoidance O(n²) at current scale; only add spatial hash after unit-count targets require it.

### 6.7 IsoTactics

- Route movement/actions through authored action maps instead of raw keyboard/mouse: `TurnSystem.cs:417-551`.
- Fix attack-range overlay to honor minimum range: `TurnSystem.cs:1343-1364`, `IsoGrid.cs:45-50`.
- Implement advertised Back action in initial action menu: `TacticalHud.cs:269-272`, `TurnSystem.cs:457-489,674-683`.
- Fail loudly on missing/mistyped unit rows instead of silently creating Enemy units: `TacticalUnit.cs:38-56`.
- Cache fog texture updates and add deterministic system disposal: `FogOfWarSystem.cs:50-73,117-228`.
- Add responsive UI/layout and cache HUD references.
- Replace static turn-system bridge with system lookup.

## 7. Existing engine facilities to adopt

Do not replace these:

- Persistent rebinding: `Engine/Runtime/InputManager.cs:410-455`.
- Input contexts: `Engine/Runtime/InputManager.cs:63-88`.
- Audio buses and mixing.
- `SessionGlobals.GlobalState` and versioned `.gamestate` serialization.
- `CurveTweenComponent`, `TimelineComponent`, `InteractionComponent`, flow fields, raycast rendering, prefab spawning.

Keep in templates:

- card effects,
- RTS selection/minimap,
- turn systems,
- survival tech trees,
- wave directors,
- genre-specific build placement.

## 8. Professional shell

After shared fixes, add a common template shell pattern:

1. Title/Start where appropriate.
2. Pause/Resume where gameplay pauses safely.
3. Options for volume, sensitivity, FOV, fullscreen, rebinding.
4. Controls screen generated from active bindings.
5. Win/lose/restart with explicit confirmation.
6. Quit behavior appropriate to desktop host/editor play mode.

Use existing audio buses, rebinding, input contexts, and session global state rather than adding new persistence systems.

## 9. Repository and onboarding cleanup

- Remove tracked Platformer build output (~41.5 MiB) unless committed demo binaries are intentional.
- Remove tracked `.scene.bak`, `.bak.1`, `.bak.2` files across all templates.
- Add per-template READMEs with:
  - launch/build instructions,
  - controls including gamepad behavior,
  - scene/gameplay architecture,
  - how to add representative content,
  - performance/scaling expectations,
  - known limitations,
  - asset credits/licenses.
- Link a template gallery from the root README.
- Remove machine-specific absolute paths from template `ProjectSettings`.

## 10. Recommended sequence

1. **P0 engine correctness**
   - script delta time,
   - sprite color conversion,
   - Survival licensing,
   - Platformer duplicate AssetID,
   - UI pointer routing.
2. **Shared UI foundation**
   - visibility,
   - buttons/focus,
   - responsive canvas/layout,
   - fonts,
   - nine-slice.
3. **Session-safe state**
   - replace static run/match/turn-system state,
   - two-host isolation tests.
4. **Template-specific correctness**
   - the per-template fixes above.
5. **Reusable primitives**
   - DataLink,
   - GridFootprintOccupancy,
   - UIProgressBar,
   - Health,
   - TriggerVolume,
   - Lifetime,
   - later fog mask.
6. **Professional shell**
   - title/options/pause/results where appropriate.
7. **Repo cleanup and onboarding**
   - build artifacts,
   - scene backups,
   - READMEs,
   - template gallery.
8. **Asset migration**
   - see [34-template-asset-upgrade-plan.md](34-template-asset-upgrade-plan.md).

## 11. Verification standard

Current tests often assert configuration rather than behavior. The professionalization pass should add:

- 30/60/120/144 Hz behavioral equivalence.
- Real gamepad-driven critical paths and rebinding.
- Unique, nonempty AssetID validation across all databases.
- UI-click-versus-world-order tests.
- Maximum-hand and multi-resolution layout tests.
- Building destruction/tile restoration tests.
- Missing-prefab payment/refund tests.
- Two-host state isolation tests.
- Actual color/render assertions.
- Before/after profiling for per-frame scans and allocations.
- Full packaged playthroughs from clean checkout.

## See also

- [00-status-and-scope.md](00-status-and-scope.md)
- [34-template-asset-upgrade-plan.md](34-template-asset-upgrade-plan.md)
