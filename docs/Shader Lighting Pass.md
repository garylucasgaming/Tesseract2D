# Shader Lighting Pass (P5 — B5 handoff)

Plan doc for the engine-side lighting pass that consumes the JuiceFX contracts. Canonical status
stays in `docs/00-status-and-scope.md`; B5 tracking is `docs/15-beta-todo.md` (item B5). The tool
side this builds on is `docs/ShaderTOOL.md` (JuiceFX P0–P4, implemented 2026-12-08). This file is
the implementation brief for P5. **Not started** — everything below is a plan, not a record.

> **Consolidated 2026-12-08:** the L1–L6 items and the locked decisions below are folded into
> `docs/LIGHTING_PLAN.md` (B5), which is now the single active plan. L1→Phase 0/1, L2→Phase 3
> binding bullets, L3→`SpriteComponent.NormalMapPath` + import settings, L4→Phase 1/4, L5→Phase 3
> alignment + Risks, L6→Locked decision 15. The two open questions are answered there (normal-map
> slot vs param → decision 7: dedicated field; lightmap format → decision 8: half-res RT). This
> doc remains as background for the JuiceFX contracts; do not start work from it.

## What JuiceFX already provides (landed, do not re-create)

- `shader.light.*` nodes and `Sample Normal Map` (RGB unpack only) emit against reserved built-ins;
  lit templates (`LitDirectional`, `LitLightMap`) validate and temp-compile.
- The emitter declares built-ins only when used (`Engine.Backend` side:
  `Editor.Backend/Shaders/Codegen/JuiceFxShaderEmitter.cs:522-540` — `EngineTime`, `EngineScreenSize`,
  `Texture2D EngineLightMap` + linear sampler). No HLSL is needed for the engine to bind them.
- The Light Map node samples `EngineLightMapSampler` at `Position.xy / EngineScreenSize`
  (`Editor.Backend/Shaders/Codegen/JuiceFxNodeRegistry.cs:809-820`).
- `EngineLightMap` is a **contract stub** on the runtime side:
  `Engine/ECS/Systems/ShaderParameterBinder.cs:27-31` (`ShaderBuiltIns.LightMapName`), never engine-bound;
  unset texture params fall back to a 1×1 **white** texture (`ShaderParameterBinder.cs:200`,
  `Engine/ECS/Systems/SpriteRenderSystem.cs:294`) so lit graphs render "fully lit" instead of garbage.
- Preview binds white or a debug texture to `EngineLightMap` (`Engine.Frontend/Host/ShaderPreviewService.cs:367`;
  frontend override `paramTextures.EngineLightMap` in `ShaderFxTool.jsx`).

## Locked decisions carried over from ShaderTOOL.md

1. Generated shaders stay **pixel-only**; the lighting pass lives in the light-buffer machinery, not in
   custom vertex shaders.
2. **Point lights belong here** — a pixel-only sprite PS has no world position, so per-pixel point
   lights were ruled out of sprite shaders and deferred to B5's light-buffer path.
3. Normal maps: **RGB unpack only** in v1 (DirectX / OpenGL flip-Y). DXT5nm and premultiply handling
   land here.
4. `EngineTime` / `EngineScreenSize` semantics are already fixed; do not change their meaning in P5.
5. Scope is 2D only, DesktopGL first. No WinForms changes; `MockGame` untouched.

## Work items

### L1 — Tier 1: falloff light accumulation (no custom shader required)
- Render-target pass accumulating 2D lights with distance falloff into a light map texture.
- This tier must work without any JuiceFX-generated effect (plain sprites get lit), per B5's tiering
  in `docs/15-beta-todo.md`.
- Output resolution / format of the light map is a P5 decision; document it in this file when chosen.

### L2 — Bind `EngineLightMap` in the render + preview paths
- When a declared effect uses `EngineLightMap` (binder already knows the name), bind the accumulated
  light map texture + the linear sampler state for that group flush, both in
  `SpriteRenderSystem` and `ShaderPreviewService`. Preserve the existing
  `End → Begin(effect) → apply params → draws → End` group order — uniforms/texture binds must not
  leak across sub-batches.
- Keep the white fallback for effects that declare but are not yet bound (e.g. before the light pass
  runs this frame), and keep the debug-binding override (preview) winning over the engine bind.
- Decide and document whether unbound-but-declared effects during Tier-1-only scenes bind the light
  map or the white fallback (normal maps without light buffers = Tier 2 partial).

### L3 — Tier 2: normal-mapped `N·L` lighting
- Depends on L1 + L2. Sprites carry normal maps; JuiceFX graphs (`shader.sampleNormalMap`,
  `shader.lightNL`, `shader.lightHalfLambert`) already consume them in-shader; the light map supplies
  accumulated light.
- Normal-map source feeding these nodes at runtime: currently authored as a texture **param** on the
  component. Decide whether B5 adds a dedicated sprite normal-map slot or keeps the param mechanism.
- **Import settings**: content pipeline premultiplies alpha / color-converts — add normal-map import
  handling so runtime RGB unpack is correct (premultiply off). DXT5nm (AG-encoded) unpack is optional;
  RGB-direct remains the baseline.

### L4 — Point lights
- Per-pixel point lights live in the light-buffer path (world position known during accumulation),
  never in generated sprite PS code. Falloff shape/range authoring is part of B5's lighting entities.
- The full lighting **editor** stays Full Release (`docs/15-beta-todo.md`); P5 ships the runtime +
  minimal authoring surfaces only.

### L5 — Screen-space alignment
- The Light Map node samples `Position.xy / EngineScreenSize`; verify/fix Y-flip and viewport
  alignment between the accumulation render target and the sprite pass (both render system and
  preview). Flag: `docs/ShaderTOOL.md` "Risks / gotchas".

### L6 — Authoring decision: light-buffer pass as graph vs built-in engine shader
- Decide whether the light-accumulation pass is authored as a JuiceFX graph or stays a built-in
  engine shader. Document the decision + rationale here when made. If graph-authored, the JuiceFX
  master-node contract needs an extension pass — treat that as a new locked decision in
  `docs/ShaderTOOL.md`, not a silent change.

## Open questions (answer in this file as they resolve)

- Light map format/resolution and whether it matches the backbuffer 1:1.
- Does `SpriteComponent` gain a normal-map field, or do normal maps stay shader params?
- Preview parity for lighting (stopwatch `EngineTime`, `FromStream` textures) — acceptable divergence
  documented in `ShaderPreviewService.cs:533`; revisit after import settings land.

## Verification checklist (record results here)

1. Plain sprites (no ShaderComponent) are lit by Tier 1 falloff lights.
2. JuiceFX Light Map graph renders the accumulated light map at runtime (L2), matching preview with
   the same debug texture.
3. Lit Directional template + normal map: directional lighting visibly correct at runtime; preview
   matches modulo the documented texture-load divergence.
4. Point lights appear in the light buffer and affect sprites.
5. Normal-map import settings round-trip: normal map renders identically preview vs runtime for
   alpha-heavy textures.
6. Sprites without lights (empty light set) still render unchanged (no black-screen regressions).
7. Batch flushing invariant holds with light-map binds (no cross-group uniform/texture leaks).

## Guardrails

- No new Engine→editor coupling: light accumulation is `Engine.Core`/render-system work; the editor
  only surfaces authoring surfaces through existing command/manifest patterns.
- Contract tests: keep `LiveViewportContractTests` `Begin` batch-source strings intact; extend tests
  for light-map binds instead of changing batch ownership.
- Serialization changes (if any normal-map slot is added) use the `t2d-serialization-verify`
  workflow; scratch-copy saved projects under `D:\GameDevelopment\TestFolderEngine\TestProject\`
  before destructive round-trip tests.
- Doc sync (`t2d-doc-sync`) only when explicitly requested after implementation.
