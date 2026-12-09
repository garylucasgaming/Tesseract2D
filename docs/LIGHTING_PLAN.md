# B5 — 2D Lighting Implementation Plan

**Source item:** B5 in `docs/15-beta-todo.md:20` — Tier 1 falloff render-target light accumulation (no custom shader required); Tier 2 normal-mapped `N·L` lighting (depends on B4). Full lighting editor stays Full Release.

**Scope of this plan:** both tiers, phased. Tier 1 = runtime light accumulation + multiply composite. Tier 2 = normal-mapped `N·L` lighting through the B4 shader pipeline. Also includes basic light modulation via curves and true cast shadows (both locked in during planning, 2026-12-08). The full lighting editor (gizmos, per-light overlays, baking UI) stays Full Release per `docs/15-beta-todo.md:36`.

**Status: PLANNED — not started.** This is an aspirational plan; verify all anchors against source before implementing (AGENTS.md hard rule 1). The two currently-implementing plans finish first; this plan starts after.

**Reference model:** the B4 shader prerequisites (`docs/SHADER_PLAN.md`, landed 2026-12-07). Reuses its in-process `EffectProcessor` path (MGFX v11, no `mgfxc`), `[AssetRef]` inspector plumbing, per-effect batching pattern, and hot-reload chain.

**Reconciliation (2026-12-08):** `docs/Shader Lighting Pass.md` (the JuiceFX P5 implementation brief) is folded into this plan — this file is now the single plan for B5. Its L1–L6 items map onto the phases below; the shader-contract items it adds are: `EngineLightMap` binding in render **and preview** paths, normal-map import settings, lightmap↔sprite-pass screen-space alignment, and the light-buffer authoring decision. That doc remains as background for the JuiceFX contracts consumed here (`docs/ShaderTOOL.md` P0–P4, landed 2026-12-08).

## Locked decisions (2026-12-08 planning discussion)

1. **Scope:** both tiers, phased sequentially; Tier 2 depends on B4 (landed).
2. **Static lighting:** runtime accumulation into a lightmap render target; "static" = dirty-flag skip, **not** a baked lightmap asset format.
3. **Light motion:** `[Curve]` field on light components + a code-defined library of pre-baked curves (sine pulse, flicker, fire); `.curve` asset override by key.
4. **Light types:** Point, Spot/Cone, Directional, Ambient.
5. **Shadows:** true cast shadows (objects behind an occluder darken), phased last; point/spot only — directional light ignores occluders.
6. **Compositing:** multiply the accumulated lightmap over the scene; lights can additionally contribute additively (glow).
7. **Normals:** per-sprite normal map texture (optional `[AssetRef(typeof(Texture2D))]` field on `SpriteComponent`), drawn into a screen-space normals render target the lighting shader samples. Normals are texture data, not shader-derived.
8. **Lightmap resolution:** half-res render target by default (cheaper, softens falloff edges); full-res as a later setting.
9. **ECS shape:** a single `LightingSystem : GameSystem` following `Editor/Templates/.cs/SystemComponent.tmpl`, with `UsedInEditor = true` so the editor live viewport shows lighting through the same path as play mode.
10. **UI:** lighting applies world-only; UI rendering is untouched.
11. **Pixel-only generated shaders:** JuiceFX-generated effects stay pixel-only; the lighting pass lives in the light-buffer machinery, never in custom vertex shaders (carried from `docs/ShaderTOOL.md`).
12. **Point lights live in the light-buffer path** — world position is known during accumulation; per-pixel point lights inside sprite PS code are ruled out.
13. **Normal unpack:** RGB-direct unpack only in v1 (DirectX/OpenGL flip-Y); DXT5nm (AG-encoded) unpack optional later; normal-map import settings must disable premultiply.
14. **Built-in uniforms frozen:** `EngineTime` / `EngineScreenSize` semantics are fixed by the B4 emitter; this plan must not change their meaning.
15. **Light-buffer authoring (resolves Shader Lighting Pass L6):** the light-accumulation pass stays a built-in engine `.fx` via the existing template path — not a JuiceFX graph. Graph-authored light-buffer passes would need a JuiceFX master-node extension pass; that is out of scope and would be a **new locked decision in `docs/ShaderTOOL.md`**, not a silent change.
16. **`EngineLightMap` binding rules (resolves Shader Lighting Pass L2):** effects that declare but are not yet bound this frame keep the white fallback (fully lit); the preview debug-texture override wins over the engine bind; the `End → Begin(effect) → apply params → draws → End` group order is preserved so texture/uniform binds never leak across sub-batches.

## Current-state anchors the plan builds on

- **Pass slot:** after `scene.Render` (tilemap) → `scene.Systems.Render`, before `RenderUI`/screen-space UI. Both hosts use this order: `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:106-147` (editor), `Engine.Desktop.Host/MonoGameFrameRenderer.cs:40-79` (play mode, letterboxed via `ViewportLayout.Fit`).
- **Batch break precedent:** `SpriteRenderSystem` already breaks/reopens the host batch for effect groups (`Engine/ECS/Systems/SpriteRenderSystem.cs:183-236`) — the lighting pass mirrors this `sb.End()` → own pass → re-open stateless (`:236`) pattern.
- **B5 contract stub:** `ShaderParameterBinder` reserves the `EngineLightMap` texture name with white-fallback (`Engine/ECS/Systems/ShaderParameterBinder.cs:27-31`, applied at `:129`, `:200`; fallback texture `SpriteRenderSystem.cs:293-309`). Tier 2 wires the real lightmap into this existing contract.
- **Curve infrastructure is complete:** `.curve` assets with `[Curve]` widget attribute (`Engine/ECS/Attributes/WidgetAttributes.cs:93`), `CurveComponent` binding pattern (`Engine/ECS/Components/CurveComponent.cs:7-20`), and `Curve.TryResolve`/`Load` by asset key (`Engine/Runtime/Curve.cs:186-208`).
- **Effects:** `.fx` compiled in-process via `EffectProcessor` (MGFX v11, no `mgfxc`); hot reload chain `ShaderSourceWatcher` → `shader.reloadEffects` → `ShaderReloadService.cs:17-75`; effects load via `ContentManager.Load<Effect>` after `AssetManager.GetContentRelativePath(..., AssetType.Effect)` (`ShaderComponent.cs:166-187`).
- **Inspector is schema-driven:** `ComponentInspectorSchemaBuilder` reflects all non-abstract `GameComponent` types (`Engine/ECS/Attributes/ComponentInspectorSchemaBuilder.cs:50`) — new components need **no** editor registration. `[AssetRef]`, `[ColorPicker]`, `[Range]`, `[HelpBox]` widgets exist in `WidgetAttributes.cs`.
- **Camera:** `Camera2D.GetViewMatrix` = translate·rotZ·scale·center (`Engine/Utilities/Camera2D.cs:24-30`), applied via `SpriteBatchState.TransformMatrix`.
- **Existing RT usage** (precedent, do not disturb): tilemap chunk baking (`Engine/Gameplay/TileMapRenderSystem.cs:19,439`), shader preview capture (`Engine.Frontend/Host/ShaderPreviewService.cs:191`). There is no post-processing/letterbox RT yet; letterboxing is viewport math (`MonoGameFrameRenderer.cs:45-60`).
- **SystemsManager ordering:** core systems registered in `Engine/ECS/Managers/SystemsManager.cs:116-120`; the render pass iterates the warm cache in registration order (`:314-342`). `LightingSystem` must register **after** `SpriteRenderSystem` so it composites over finished sprite output.

## Components (`Engine/ECS/Components/`)

Flatten shared light fields per component (per `ComponentSerializer` conventions; no inherited serialized base).

Shared field set on every light component:

| Field | Type / widget | Notes |
| --- | --- | --- |
| `Color` | `Vector3` / `[ColorPicker]` | mirrors `SpriteComponent` tint style |
| `Intensity` | float / `[Range]` | multiplier on contribution |
| `Radius` / `Energy` | float / `[Range]` | falloff extent (directional/ambient ignore) |
| `FalloffPower` | float | curve sharpness of the falloff |
| `Static` | bool | skip re-accumulation unless dirty (moved, edited, enabled) |
| `ModulationCurve` | string / `[Curve]` | empty = none; `builtin/*` = library; else `.curve` asset key |
| `ModulationMode` | enum | Intensity / Radius / Both |
| `BlendMode` | enum | Multiplicative / Additive |
| `CastShadows` | bool | Phase 4 |

- **`PointLight2D`** — radial falloff from position.
- **`SpotLight2D`** — adds `ConeAngle`, `ConeFalloff`; cone direction follows entity transform rotation.
- **`DirectionalLight2D`** — no radius; Tier 1 = uniform tinted fill (indistinguishable from ambient without normals); Tier 2 = true `N·L` from light direction.
- **`AmbientLight2D`** — scene-wide fill floor, clamped additive base in the lightmap.
- **`LightOccluder2D`** — box or polygon vertices + `ShadowStrength` (Phase 4).

Multiple light components per entity are supported; the system query unions all light types.

## `LightingSystem` (`Engine/ECS/Systems/LightingSystem.cs`)

Per `SystemComponent.tmpl`: `RequiredComponents = Query.Has<TransformComponent>().And(Query.Or(<each light component>))`, `IsEnabled = true`, `UsedInEditor = true`, `UpdatePolicy = FrameUpdate`.

- **Ownership:** owns the half-res lightmap RT and (Tier 2) the normals RT. Creates/resizes on viewport change. Must account for the letterbox scale in play mode (`MonoGameFrameRenderer.cs:45-60`) and the editor camera view matrix so lighting aligns with the composited scene region.
- **Update:** advances per-light time and evaluates curve modulation; static lights only re-evaluate when dirty.
- **Render pass:**
  1. `sb.End()` host batch → bind lightmap RT.
  2. Draw ambient fills (clamped additive floor so unlit regions are not pure black).
  3. Draw per-light contribution — Tier 1: runtime-generated radial (point) / cone (spot) gradient textures tinted by light color, additive; Tier 2: the lighting `.fx` effect sampling the normals RT, with the lightmap exposed through the `EngineLightMap` binder contract.
  4. Shadow pass (Phase 4): per-light 1D radial shadow map rasterized from `LightOccluder2D` geometry; point/spot only.
  5. Composite: `Begin` the host batch stateless with a multiply draw of the lightmap over the world region, then re-open the host batch exactly as `SpriteRenderSystem.cs:236` does.

## Tier 2 specifics

- `SpriteComponent` gains optional `NormalMapPath` (`[AssetRef(typeof(Texture2D))]`, mirroring `TexturePath` at `Engine/ECS/Components/SpriteComponent.cs:44-47`).
- **Normals pass:** sprites with a normal map are drawn into the normals RT with a small normal-mapping SpriteBatch effect, using the same camera transform — reuses the per-effect sub-batching pattern (`SpriteRenderSystem.cs:149-184`).
- The lighting shader is authored as `.fx` through the existing template/allowlist path (`Editor/Templates/.fx/Effect.fx`, `ProjectFileCommands.cs`), so in-process compile + hot reload work with no new machinery.
- Normals RT at half-res to match the lightmap; full-res normals is a later setting.
- Known interaction: effect sprites currently render *after* non-effect sprites (`SpriteRenderSystem.cs:105-109`); the composite must run after both groups — document with a comment and cover in verification.
- **Runtime binding (`EngineLightMap`, Shader Lighting Pass L2):** when a declared effect uses `EngineLightMap` (`ShaderParameterBinder` already reserves the name, `Engine/ECS/Systems/ShaderParameterBinder.cs:27-31`), bind the accumulated lightmap RT + the linear sampler for that group flush — in **both** `SpriteRenderSystem` and `ShaderPreviewService` (`Engine.Frontend/Host/ShaderPreviewService.cs:367` currently binds white/debug). Per decision 16: white fallback for declared-but-unbound, preview debug override wins, group order untouched.
- **Normal-map source (resolves the P5 open question):** the dedicated `SpriteComponent.NormalMapPath` slot is the authoring surface feeding `shader.sampleNormalMap` / `shader.lightNL` / `shader.lightHalfLambert` at runtime; shader texture params remain usable for preview/one-off overrides, but the component field is authoritative.
- **Import settings:** the content pipeline premultiplies alpha / color-converts on import — add normal-map import handling (premultiply off) so runtime RGB unpack is correct. DXT5nm unpack optional; RGB-direct is the baseline.
- **Screen-space alignment (Shader Lighting Pass L5):** the JuiceFX Light Map node samples `Position.xy / EngineScreenSize` (`Editor.Backend/Shaders/Codegen/JuiceFxNodeRegistry.cs:809-820`), so the lightmap RT must align with the sprite pass — verify/fix Y-flip and viewport alignment in both the render system and preview, including play-mode letterbox offsets (`MonoGameFrameRenderer.cs:45-60`) and the editor camera view matrix.
- **Preview parity:** the documented preview divergence (stopwatch `EngineTime`, `FromStream` textures, `ShaderPreviewService.cs:533`) is acceptable in v1 for lighting; revisit after normal-map import settings land.

## Built-in curve library

Code-defined `Curve` instances (no engine-shipped asset files): `builtin/sine-pulse`, `builtin/flicker`, `builtin/fire` (combined radius jitter + intensity flicker). Resolution order in `ModulationCurve`: empty → no modulation; `builtin/*` → library; otherwise `Curve.TryResolve` by asset key (`Engine/Runtime/Curve.cs:186-208`). This satisfies the "one curve per file" decision for user curves while keeping zero-authoring defaults.

## Phases

### Phase 0 — RT plumbing & no-op composite (gate)
- `LightingSystem` shell, RT lifecycle (create/resize/dispose), identity white lightmap composite that is a visual no-op.
- Register after `SpriteRenderSystem` in `SystemsManager.EnsureCoreSystems`.
- **Verify:** editor viewport + letterboxed play mode unchanged; `ArchitectureTests` green.

### Phase 1 — Tier 1 falloff lighting
- Point/Spot/Directional/Ambient components; runtime gradient texture generation; accumulation + multiply composite; static/dirty tracking; additive `BlendMode`.
- Serialization round-trips in `Engine.Tests` (`ComponentSerializer.ExportComponent/ImportComponent` pattern, `ComponentSerializerTests.cs:22,60`).

### Phase 2 — Curve modulation
- `[Curve]` field, built-in curve library, runtime evaluation in `Update`.
- Unit tests for curve resolution (builtin/asset/empty) and modulation math.

### Phase 3 — Tier 2 normal-mapped lighting
- `SpriteComponent.NormalMapPath`; normals RT pass; lighting `.fx` (N·L + falloff); `EngineLightMap` binder wiring replacing the white fallback.
- Bind the real lightmap through the `EngineLightMap` contract in **both** `SpriteRenderSystem` and `ShaderPreviewService`, preserving batch group order; white fallback stays for declared-but-unbound (per decision 16).
- Normal-map import settings (premultiply off); lightmap↔sprite-pass Y-flip/screen-space alignment fix in render + preview.
- `.fx` hot reload verification through the existing chain.
- **Verify:** plain sprites (no `ShaderComponent`) lit by Tier 1; JuiceFX Light Map graph renders the accumulated lightmap at runtime matching preview with the same debug texture; Lit Directional template + normal map visibly correct at runtime; sprites with an empty light set render unchanged; batch-flush invariant holds with light-map binds (no cross-group texture/uniform leaks); normal maps render identically preview vs runtime for alpha-heavy textures.

### Phase 4 — Cast shadows
- `LightOccluder2D` (box/polygon, `ShadowStrength`); per-light 1D shadow map for point/spot; footprint-blocking mode as the cheap fallback.
- Stated limitation: directional light ignores occluders.

### Phase 5 — Polish
- Full-res lightmap setting; performance pass; `docs/15-beta-todo.md` B5 status update **only if requested** (opt-in doc sync rule).

## Verification

- `Engine.Tests`: serialization round-trips for all new components; curve resolution tests; `ComponentInspectorSchemaBuilderTests` coverage for new fields; `ArchitectureTests` green (no `Engine.Core` → editor dependencies).
- Manual: scratch copy of a `D:\GameDevelopment\TestFolderEngine\TestProject\` project — add lights in the editor viewport, confirm play-mode letterboxed lighting matches, `.fx` hot reload of the lighting shader, static light dirty behavior.
- Shader-contract checklist (from `docs/Shader Lighting Pass.md`): the JuiceFX Light Map node's runtime output matches preview; normal-map import settings round-trip (alpha-heavy textures identical preview vs runtime); `LiveViewportContractTests` `Begin` batch-source strings unchanged — extend tests for light-map binds rather than changing batch ownership.
- No `Engine.Tests`/saved-project runs beyond what is explicitly requested per AGENTS.md; targeted suites only.

## Risks & constraints

- **LDR clamp:** additive values > 1 clamp at the RT (8-bit surface). HDR surface format (e.g., `HalfSingle`) is a possible later option, out of scope.
- **Per-light shadow maps** are point/spot-only; directional-light shadows stay out of scope.
- **`Engine.Gameplay` is a placeholder** — all work goes in `Engine/ECS/`, not there (AGENTS.md hard rule 1).
- **Editor viewport parity:** `FrontendViewportRenderer` and `MonoGameFrameRenderer` both feed `IFrameRenderer.Render` (`Engine/Runtime/GameHost.cs:325-328`); RT sizing must be correct in both paths, including letterbox offsets.
- **Keep `Engine.Core` decoupled from the editor** (hard rule 2): `LightingSystem` reaches hosts/context only via `ContextScene.Context` (`SystemsManager.cs:325`), never static editor bridges.
- **Y-flip / alignment:** the Light Map node samples `Position.xy / EngineScreenSize`; a mismatch between the lightmap RT size/offset and the backbuffer (letterbox scale in play mode, editor camera view matrix) silently misplaces lighting — flagged as a gotcha in `docs/ShaderTOOL.md` "Risks / gotchas".
- **Preview parity:** preview uses stopwatch `EngineTime` and `FromStream` textures (`ShaderPreviewService.cs:533`); lit-template preview vs runtime may diverge slightly until normal-map import settings land.
- Scope stays 2D, DesktopGL for Alpha (hard rule 4).
