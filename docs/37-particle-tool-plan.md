# 37 — Particles Tool Plan (Editor)

Plan for a dedicated `particles` authoring tool in the React editor host. Status: **Implemented (2026-12-17)** — T1–T5 landed (`particles` builtin #28, `ParticleTool.jsx`, `Editor.Backend/Particles/` commands, bundle presets, tests). Depends on the runtime particle system in [36-particle-system-plan.md](36-particle-system-plan.md) (M1–M3 minimum; the tool is buildable only after the runtime lands) — the runtime has landed.

## 1. Objective

A built-in editor tool for authoring `ParticleEmitterComponent`s with a **live preview**, replacing blind inspector tuning (numbers + curve refs, no feedback) with an authoring surface in the same spirit as Unity's Shuriken inspector. Shader authoring stays entirely in the existing `juicefx` tool — this tool consumes its output, never re-implements it.

## 2. Context & patterns to copy

- **Active editor:** React host (`Engine.Frontend` + `Editor.Backend`); boundary rules in [08-react-editor-boundary.md](08-react-editor-boundary.md) — no engine types over the bridge (camelCase DTO records only), no `Engine.Core`/`Engine.Content` references from `Engine.Frontend`, fast synchronous handlers.
- **Tool pattern:** the `sprite-editor` builtin — `Engine.Frontend/tools/builtins/sprite-editor/` (`tool.json` + `README.md`) + React component, backend commands registered in `Engine.Frontend/Host/EditorBackendHost.cs` (~line 149 block). The repo ships 28 built-in tools with matching `tool.json` manifests.
- **Live viewport:** the existing live DesktopGL viewport contract (`FrontendViewportRenderer.cs:141-143` render chain); the runtime's `ParticleUpdateSystem`/`ParticleRenderSystem` already simulate and draw in the editor viewport (`UsedInEditor = true`, [36-particle-system-plan.md](36-particle-system-plan.md) §3.3), so preview is render-side only — no new simulation path.
- **Inspector integration is free:** component + fields appear in scene-graph/inspector automatically via reflection (`Editor.Backend/Scenes/EditorSceneSession.cs:368-383`, `Editor.Backend/Properties/PropertySchemaService.cs:41, 515`); this tool adds the *rich* authoring surface on top.
- **Shader section:** reuse the JuiceFX flow (`Editor.Backend/Shaders/JuiceFxCommands.cs:33-63`) — the tool links to/picks an Effect asset key for `ShaderComponent.EffectPath` and edits explicit `ShaderParameterValue`s the same way the Shader Parameters section does (`Engine/ECS/Components/ShaderComponent.cs:80-81`).

## 3. Tool scope

### 3.1 Editor surface (React)

- **Emitter form:** grouped sections (Emission / Main / Over-Lifetime / Behavior / Renderer) mirroring the component property groups in [36](36-particle-system-plan.md) §3.1; edits dispatch through the normal scene editing command path (rejected while playing, per `Editor.Backend/Commands/CommandDispatcher.cs:56-62`).
- **Live preview panel:** the selected GameObject's emitter simulated in the live viewport (selection-focused camera framing or an inset canvas fed by the viewport frame pipeline — decide at design time against the existing frame renderer contract, `Editor.Backend/Viewport/EditorViewportFrameRenderer.cs:12-28`).
- **Curve editing passthrough:** over-lifetime curve properties open/edit `.curve` assets in the existing curve authoring flow rather than embedding a second curve editor.
- **Preset library:** starter emitters (fire, smoke, sparks, rain) as one-click templates applied to the selected GameObject.
- **Shader link-out:** per-emitter Effect asset picker + parameter list; "Open in JuiceFX" affordance for graph editing.

### 3.2 Backend

- New commands in `Editor.Backend` following the command conventions (e.g. `particles.applyPreset`, `particles.duplicateAsVariant`), `tool.json` manifest alongside the other builtins, typed bridge entries for any new DTOs.
- **Preset storage decision (resolved 2026-12-17):** starter presets ship as camelCase JSON files in the tool bundle (`tools/builtins/particles/presets/*.json`) applied via `particles.preset.list`/`particles.applyPreset`, following the `ThemePresetService` pattern — no database schema coupling, no project-file writes; revisit if preset sharing across projects needs manifest wiring.

## 4. Milestones

1. **T1 — Tool skeleton:** `tool.json` + React component + backend command stub, opens from the tools bar.
2. **T2 — Emitter form + command path:** full property surface editing the selected `ParticleEmitterComponent` via scene commands.
3. **T3 — Live preview:** viewport-driven preview of the selected emitter (play/pause, restart, scrub of the emitter clock).
4. **T4 — Curve passthrough + shader link-out.**
5. **T5 — Preset library + starter content.**

## 5. Verification

- `npm run build` (Vite SSR smoke, `render-smoke.mjs:12-63`) plus `Engine.Frontend.Tests` source-contract additions (source-contract only, never mounts React).
- `Engine.Frontend.Tests/` contract tests updated in the same change if any canonical viewport/A12 phrasing changes (per [00-status-and-scope.md](00-status-and-scope.md)).
- Build affected `.csproj` individually with .NET 8.

## See also

[36-particle-system-plan.md](36-particle-system-plan.md) · [08-react-editor-boundary.md](08-react-editor-boundary.md) · [20-pixel-art-tool-plan.md](20-pixel-art-tool-plan.md) (pattern reference) · [00-status-and-scope.md](00-status-and-scope.md)
