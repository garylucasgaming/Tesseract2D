# 15 — Beta v1 Plan

**Status:** `Active` — the task queue to carry the project from Alpha v1 to Beta v1. Alpha v1 was realized 2026-12-04 (the `A41` Build button smoke test; archived queue: [archive/14-alpha-todo.md](archive/14-alpha-todo.md)).

## Planning Rules

- Primary driver: a post-Alpha Dwarf Fortress / RimWorld-style colony sim (3D noise voxel world rendered as z-level slices through layered tilemaps).
- Build one shared React node-graph framework (`graph.*` commands + versioned YAML-DTO assets + runtime player, no codegen) and reuse it across Dialogue, Noise, Animation Tree, and Shader Forge.
- Ship each B item as a vertical slice: editor UI → versioned asset → runtime player → verification.

## B-Series Sequence

- **[ ] B1 — Inspector attributes(completed), Timeline MVP(completed), Curve editor(completed):** Real `[Editor*]` attributes in `Engine.Core` (`Slider/Range/Toggle/Color/Multiline/AssetReference/Dropdown/ReadOnly`) surfaced as `DisplayHint` by `PropertySchemaService`; `.timeline` event-chain/delay asset + lane editor + runtime system (MVP: event chains + waits only — no looping, no pause, no curve integration; see `docs/timelinemvp_plan.md`); single-curve `.curve` files (linear/monotone-cubic/smooth); custom gizmo wizard + viewport toggles.
- **[ ] B2 — Node-graph framework + Dialogue tool:** Shared pan/zoom/typed-port React graph editor + `graph.*` (`list/open/save/validate`); branching dialogue nodes referencing Database rows by `AssetID`/`DisplayName`, `GameEvent` hooks, runtime player, variables backed by global/save-state store.
- **[ ] B3 — Noise graph + Animation tree:** `.noise` deterministic seedable sampler (FastNoiseLite interface: Perlin/Simplex/Value/Worley/White, warp/remap/invert/falloff, math combines, `.curve` refs, first-class FBM params, 2D/3D/z-slice fog previews); Animation state tree per `.sprsheet` with `GameEvent` transitions + runtime sheet switcher.
- **[ ] B4 — Shader prerequisites + Shader Forge (late Beta):** `.fx` → `mgfx` via dev-branch Content Pipeline (never spawn `mgfxc` from editor), shader preview viewport, node graph compiling to pipeline effects.
- **[ ] B5 — 2D lighting:** Tier 1 falloff render-target light accumulation (no custom shader required); Tier 2 normal-mapped `N·L` lighting (depends on B4). Full lighting editor stays Full Release.

## Preferences Refactor

Source: [Preferences_Refactor_Plan.md](Preferences_Refactor_Plan.md). Work lives in `Editor.Backend` settings commands and `Engine.Frontend` React/viewport code; no `Engine.Core` coupling, no WinForms changes.

### Archived

- [x] P1 — Fix color-picker defaults — 2026-12-06: `generate-theme.mjs` also emits `frontend/src/generated/themeDefaults.js` (token → default hex, semantic aliases resolved); `ColorPicker.jsx` uses it instead of the hardcoded `'#080416'` fallback.
- [x] P2 — Global effect toggles — 2026-12-06: `ThemeFx` in `UserSettingsDto.cs` (normalized missing→`true`, validated in `SettingsCommands.cs`), `theme.preview.set` accepts `themeFx` (no persistence), `theme.js`/`EditorShell.jsx` toggle `--t2d-glow-*`/`--t2d-bloom-*`, `FrontendGame.DrawAmbientGlow` gated by `viewportAmbientGlow`, "Effects" section in `PreferencesTool.jsx`; old settings files without `themeFx` load all-`true` and round-trips preserve it.
- [x] P3 — Custom CSS, CSS inspector, file-based presets — 2026-12-06: `user-theme.css` + enable sidecar next to `settings.json` (never in settings JSON), backend commands `theme.usercss.get/set/clear`, `theme.cssinfo.get`, `theme.preset.list/apply/import` (built-in presets in `tools/builtins/preferences/presets/` + user app-data presets), tabbed `PreferencesTool.jsx` (Colors/Effects/CSS/Presets), user CSS injected as `<style id="t2d-user-css">` after `styles.css` and re-applied on `SettingsChanged`; all new commands are public backend commands listed by `command.describe`.

## Carried Decisions & Exclusions

- **Carried Alpha scope decisions:** databases double as the localization + data-object store (no separate localization subsystem); UI stays in the engine's ECS scene world (no external UI frameworks — Gum/Avalonia were abandoned); tools are first-class dockable React surfaces over typed commands/events; the author's dev-branch content pipeline is authoritative and `MockGame` stays an unwired sentinel.
- **Deferred within/later Beta:** `GameManager`-owned save state; pathfinding; particles; pixel/atlas/font/sfx tools; YAML diff/merge; AI bridge auth/MCP wrapper.
- **Full Release v1:** networking, build/deploy profiles, packaged tool/mod distribution, UI layout editor, visual scripting/behaviour trees, audio mixer, 2D lighting editor, replay recorder, custom content processors.
- **Excluded:** 3D rendering, collaborative editing, AI asset generation, procedural level generation, cloud sync, cutscene timeline, skeletal 2D animation, Lua, Vulkan/other backends, separate localization system.
- **Decisions (2026-12-02/03):** Phasing `B1 → B2 → B3 → B4`, `B5` 2D lighting in two tiers; one curve per file; timeline MVP = event chains + delays; FBM params are first-class node properties; real `Engine.Core` attributes (not string-matched); editor never spawns `mgfxc`.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [archive/14-alpha-todo.md](archive/14-alpha-todo.md)
