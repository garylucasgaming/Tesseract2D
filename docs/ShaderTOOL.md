# JuiceFX — Node-Based Sprite Shader Tool

Plan doc. Canonical status stays in `docs/00-status-and-scope.md`; this file is the implementation
brief for the JuiceFX vertical slice (supersedes the "Shader Forge" naming in `docs/SHADER_PLAN.md`
and `docs/15-beta-todo.md` B4/B5 prose). Written to be executable by subagents without re-deriving
decisions. Reviewed 2026-12-08 against source (`SpriteRenderSystem`, `ComponentSerializer`,
`ShaderPreviewService`, `ShaderSourceWatcher`, tool/contract tests).

## Locked decisions (2026-12-08)

1. Tool name/id: **JuiceFX** (`juicefx`), menu `Window/JuiceFX`. UI is a **clone** of
   `GraphEditorTool.jsx` — no shared-canvas refactor; the generic graph editor is slated for removal.
   No undo in v1 (consistent with existing graph tools) — stated, not implied.
2. Assets: authored graphs live in `Content/Assets/Shaders/*.shaderfx`; generated HLSL goes to
   `Content/Assets/Effects/JuiceFX/*.fx`. Effect key is `JuiceFX/<name>` — relative to `Effects`,
   never `Effects/...` (fix the wrong HelpBox text in `ShaderComponent`).
3. Generated shaders are **pixel-only**: no custom vertex shader; SpriteBatch's default VS stays
   bound and the PS receives `COLOR0`/`TEXCOORD0`. `MatrixTransform` is still set defensively in
   `SpriteRenderSystem` + preview for hand-written VS effects. An opt-in vertex master is a later
   path, not v1.
4. **Arbitrary shader parameters in this pass** — typed param storage on `ShaderComponent`,
   serializer support, runtime binder, per-parameter batching, dedicated Inspector section, and a
   `@juicefx` metadata contract inside the generated `.fx`.
5. UV, normal maps, and lighting nodes land in this pass. The B5 lighting renderer is separate;
   the handoff is a reserved `EngineLightMap` texture + `EngineScreenSize`/`EngineTime` built-ins.
6. Normal maps: **RGB unpack only** (DirectX/OpenGL-Y-flip variants). DXT5nm + premultiply issues
   are deferred to B5 integration.
7. Per-pixel **point lights are out of scope** for sprite shaders (pixel-only PS has no world
   position). Point lights belong to B5's light-buffer path.
8. Save flow gates on a successful **temp one-file compile**: a graph that fails to compile never
   overwrites the existing `.fx`. Preview never writes project files.
9. Legacy `Color`/`Strength` fields on `ShaderComponent` stay for compatibility; explicit params
   override them and the Inspector hides legacy fields when a same-named param exists.
10. Acceptance for compilation is the **viewport render** (temp compile + preview); a full project
    build is a spot-check, not a gate. No dependency on the archived B4 manual checklist.

## Architecture

```
Content/Assets/Shaders/foo.shaderfx      authored graph (YAML, shared graph DTO)
        │ validator (one master, no cycles, supported nodes, unique param names)
        ▼
HLSL emitter (pixel-only, line map, @juicefx param annotation)
        │
        ├─ temp one-file compile ──► preview PNG (existing RenderTarget→dataUrl path)
        └─ on successful compile: write Content/Assets/Effects/JuiceFX/foo.fx
                                          │ project content build (existing)
                                          ▼
                                   foo.mgfx
                                          │
                                          ▼
                    ShaderComponent.EffectPath = "JuiceFX/foo"
                    SpriteRenderSystem per (effect, param-signature) sub-batch
```

- `.shaderfx` uses the existing graph serializer (`Engine/Serialization/GraphSerializer.cs`) — no
  new DTO format; extension + master-node contract enforced by the JuiceFX service.
- `ShaderSourceWatcher` already watches `Assets/Effects` recursively for `*.fx`
  (`Engine.Frontend/Host/ShaderSourceWatcher.cs:66`), so generated writes trigger the existing
  build + live hot-reload path for free.
- Verify the content build's `*` wildcard tolerates `.shaderfx` under `Assets/Shaders`; if it
  errors/warns on unknown extensions, add `Exclude<WildcardRule>("*.shaderfx")` in
  `Engine.Content/Builder/DynamicBuilder.cs:33-55`.
- Deleting a `.shaderfx` must also remove the orphaned `Effects/JuiceFX/<name>.fx` (or surface a
  warning in the tool) so dead effects don't accumulate in the picker.
- Add `.shaderfx` to the generic file-creation allowlist (`ProjectFileCommands.cs:658`) mirroring
  `.fx`, so sources are creatable outside the tool.

## Runtime contracts (Engine.Core)

### Parameters

```csharp
public enum ShaderParameterKind { Float, Int, Bool, Vector2, Vector3, Vector4, Color, Texture }

public sealed class ShaderParameterValue
{
    public string Name;                 // valid HLSL identifier, unique
    public ShaderParameterKind Kind;
    public float Number;                // Float/Int/Bool
    public Vector4 Vector;              // Vector2/3/4/Color
    public string? TexturePath;         // Texture (asset key relative to Textures)
}
```

- `ShaderComponent.Parameters` = `List<ShaderParameterValue>`, marked so the generic schema does
  not render it (custom Inspector section instead — collections are not editable in React,
  `InspectorTool.jsx:853`).
- `ComponentSerializer` only imports `List<int>`/`List<string>` today
  (`Engine/Serialization/ComponentSerializer.cs:226`). Add a **targeted** export/import branch for
  `ShaderParameterValue` (dictionary form: `Name`, `Kind`, `Number`, `Vector`, `TexturePath`).
  Use the `t2d-serialization-verify` workflow for this change. Do not generalize the serializer.
- `ShaderComponent.LoadEffect` loads texture params through the ContentManager (never serialized).
  Missing texture → log + skip (binder no-ops). Hot reload clears textures with the effect.
- **Binder**: `ShaderParameterBinder.Apply(effect, parameters, textures, builtIns)` applies typed
  params by name → legacy `Color`/`Strength` → built-ins. Replace the reflection-based
  `ApplyParameters` in `SpriteRenderSystem.cs:248` with it; the preview service uses the same
  binder so behavior cannot diverge.
- **Batching**: group key becomes `EffectPath + "|" + canonicalParameterSignature` (sorted,
  invariant-culture values, texture asset keys included). `SpriteRenderSystem.cs:142` currently
  groups by effect key only — change it. Identical params still share one batch; differing params
  (or normal maps) split batches. Document this; `SpriteComponent.Colour` remains the cheap
  per-sprite tint.
- **Signature invalidation**: `ParameterSignature` is computed lazily and invalidated on any
  `Parameters` mutation. Gameplay scripts mutating params at runtime re-bucket the sprite every
  frame — correct but a performance caveat; document it.
- **Per-group uniform invariant (load-bearing)**: groups sharing an Effect instance are safe only
  because each group flushes (`sb.End()`) before the next group sets uniforms. Preserve the exact
  `End → Begin(effect) → ApplyParameters → draws → End` order in `SpriteRenderSystem.cs:167-200`.

### Built-in uniforms (engine-set, only when declared by the effect)

| Name | Type | Set by |
| --- | --- | --- |
| `EngineTime` | float | accumulated `deltaTime` in `SpriteRenderSystem.Update`; preview uses a stopwatch |
| `EngineScreenSize` | float2 | current render-target viewport size (render system + preview) |
| `EngineLightMap` | Texture2D + sampler | B5 lighting renderer (contract stub now; engine binds later) |

Reserved names the emitter must never collide with: `SpriteTexture`, `SpriteTextureSampler`,
`MainPS`, the built-ins above, HLSL keywords.

**Texture fallbacks**: unset texture params (including `EngineLightMap` before B5) fall back to a
1×1 white texture — masks are the common case, and a lit light-map graph must render visibly in
preview instead of sampling garbage. Black is wrong for masks.

**Preview/runtime divergence note**: `ShaderPreviewService` loads textures via
`Texture2D.FromStream` (`ShaderPreviewService.cs:283`), which reads raw data without the content
pipeline's premultiply/color handling — actually *better* for normal maps than ContentManager
loading. Comment this in code: preview and scene can legitimately differ for alpha-heavy textures
until B5 fixes import settings.

### MatrixTransform fix (Gate 0 of implementation)

MonoGame does not set `MatrixTransform` on custom effects. In `SpriteRenderSystem` (before
`ApplyParameters`) and in `ShaderPreviewService`, when the effect declares `MatrixTransform`:

```csharp
var vp = sb.GraphicsDevice.Viewport;
Matrix.CreateOrthographicOffCenter(0, vp.Width, vp.Height, 0, 0, -1, out var projection);
effect.Parameters["MatrixTransform"]?
    .SetValue((batchState.TransformMatrix ?? Matrix.Identity) * projection);
```

Preview passes identity. Also convert `Editor/Templates/.fx/Effect.fx` to **pixel-only** (delete
the VS + `MatrixTransform`; keep `SpriteTexture` sampler + `COLOR0`/`TEXCOORD0` input struct +
`SpriteDrawing`/`P0` + `PS_SHADERMODEL` defines). Do not modify the `Begin` source strings
asserted by `Engine.Frontend.Tests/LiveViewportContractTests.cs:149-174` — this fix lives inside
`DrawSprites`, not batch ownership.

## Codegen contract

### Master node

`shader.master` inputs (all optional except Base Color):

| Input | Type | Default |
| --- | --- | --- |
| BaseColor | data:float4 | float4(1,1,1,1) |
| Normal | data:float3 | (0,0,1) |
| Lighting | data:float3 | (1,1,1) |
| Emission | data:float3 | (0,0,0) |
| Alpha | data:float | 1 |
| AlphaClip | data:float | 0 |

Final color: `rgb = BaseColor.rgb * Lighting + Emission; a = BaseColor.a * Alpha;` then
`* input.Color` (vertex tint preserved). Two stated choices:
- **Emission is tinted by vertex color** like everything else — consistent with SpriteBatch, but a
  "glows in the dark" effect darkens with `SpriteComponent.Colour`. Documented so nobody is
  surprised.
- **AlphaClip = 0 emits no `clip()` instruction at all.** `clip(a - 0)` is not a no-op: it discards
  texels with `a == 0`, punching holes in transparent sprite edges, and adds cost. Only emit
  `clip(a - AlphaClip)` when the AlphaClip input is actually connected (or > 0).

### Generated `.fx` shape (pixel-only)

```hlsl
#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

Texture2D SpriteTexture;
sampler2D SpriteTextureSampler = sampler_state { Texture = <SpriteTexture>; };

// @juicefx {"version":1,"source":"Shaders/foo.shaderfx","parameters":[...]}
float4 Tint = float4(1,0,0,1);          // uniform w/ default (verify initializer works)
float Strength = 1;
Texture2D NormalMap;                     // texture params have no HLSL default
sampler2D NormalMapSampler = sampler_state { Texture = <NormalTexture>; MinFilter=Linear; MagFilter=Linear; };

struct SpritePixelInput { float4 Color : COLOR0; float2 TextureCoordinates : TEXCOORD0; };

float4 MainPS(SpritePixelInput input) : COLOR {
    float4 n0 = tex2D(SpriteTextureSampler, input.TextureCoordinates);
    /* node statements in DFS post-order, one per node, prefixed // node:<id> */
    return <master expr> * input.Color;
}

technique SpriteDrawing { pass P0 { PixelShader = compile PS_SHADERMODEL MainPS(); } };
```

- PS input may also include `float4 Position : SV_POSITION;` (with the `#define SV_POSITION
  POSITION` OpenGL shim) when `screenUV`/`EngineScreenSize` nodes are used.
- The `@juicefx` annotation is a **single-line JSON** object, **parsed from the `.fx` source file
  on disk — never from the compiled effect** (comments do not survive compilation). The Inspector
  and the tool both parse it, so hand-written `.fx` files can expose params by adding the same
  line.
- Maintain a line→node-id map for compile diagnostics; map pipeline logger messages back to nodes.
- Emitter lives in `Editor.Backend/Shaders/Codegen/` as a C# registry keyed by node-type id
  (`Editor.Backend/Graphs/NodeTypeRegistry.cs` descriptors stay pure editor metadata; no HLSL in
  YAML for v1).
- Emit uniform defaults as HLSL initializers; **test first** — if the compiler drops them, fall
  back to Inspector-seeded defaults and note it here.
- Numbers invariant-culture; sanitize node ids into `n<index>` variables; orphan nodes warn;
  deterministic DFS post-order with stable sort so golden tests hold.
- Temp compile: dedicated `ContentBuilder` subclass over a temp dir (source and output siblings,
  never nested), `TargetPlatform.DesktopGL`, logger captured into diagnostics. One compile at a
  time. Same pipeline as the project build (no `mgfxc` spawn — repo rule).

### Port types & conversion

Types: `data:number` (=float), `data:float`, `data:float2`, `data:float3`, `data:float4`,
`data:texture2d`. Add a numeric-family compatibility rule to
`NodeGraph.ArePortTypesCompatible` (`Engine/Runtime/NodeGraph.cs:147`) plus the two JSX mirrors,
then convert in codegen: scalar→vector = broadcast; vector→scalar = `.x`; float4→float3 = `.rgb`;
float3→float4 = append 1; float2→float3 = append 0. `data:texture2d` only connects to texture2d.

## Node library (v1)

- **Input:** Sprite Texture (RGBA/R/G/B/A), UV, Screen UV, Vertex Color, Time.
- **Params:** Float, Int, Bool, Vector2/3/4, Color, Texture2D (property nodes; Name + Default).
- **Constants:** Float, Color (baked literals — distinct from params).
- **UV:** Tiling/Offset, Rotate, Polar, Scroll.
- **Math:** Add, Subtract, Multiply, Divide, Lerp, Min, Max, Saturate, Clamp, Power, Abs, Sin,
  Cos, Dot, Normalize, Length, Step, SmoothStep, Remap.
- **Vector:** Split (RGBA), Combine.
- **Color:** Grayscale, Posterize, Contrast/Brightness, Tint.
- **Texture:** Sample Texture, Sample Normal Map (unpack mode: RGB-DirectX / RGB-OpenGL flip-Y;
  strength blends toward (0,0,1)).
- **Lighting:** Light Direction (param), Light Color (param), Ambient, N·L, Half-Lambert,
  Light Map (+Strength; samples `EngineLightMap` at Screen UV).
- **Output:** Master.

All ids prefixed `shader.*`. Descriptors in `Editor.Backend/Graphs/NodeTypes/shader.*.nodetype.yaml`.

## UI (clone of GraphEditorTool)

- `Engine.Frontend/frontend/src/components/ShaderFxTool.jsx` + `tools/builtins/juicefx/tool.json`;
  map in `ToolHost.jsx`. Palette filtered to `shader.*`.
- Inline property widgets: existing bool/number/options/string **plus** color (hex + swatch) and
  texture (asset key with `assets.keys` datalist).
- Right panel: preview (checker / texture input, debounced ~600ms like NoiseEditorTool), parameter
  values, generated-code viewer, diagnostics with node highlighting.
- Commands: `juicefx.list/get/open/save/validate/preview`; registered in
  `Engine.Frontend/Host/EditorBackendHost.cs:151-158` area.
- Templates (seeded graphs, no files required): Unlit Sprite, Lit Sprite (Directional),
  Lit Sprite (Light Map).

## Inspector parameter editor

- Dedicated **Shader Parameters** section in `InspectorTool.jsx` when the component is
  `ShaderComponent` (not a generic schema kind).
- `shader.params.describe` (effect key → parse `@juicefx` annotation from `Assets/Effects/<key>.fx`
  source on disk), `shader.params.get`, `shader.params.set` (typed list). Register + test all
  three.
- Controls: float slider (min/max), int, bool, color picker, vector fields, enum dropdown, texture
  picker. Seed missing values from defaults on assignment; prune values for removed params;
  hide legacy `Color`/`Strength` when same-named params exist.
- Reuse the same React editor component inside the JuiceFX preview panel.

## Phases

**P0 — Runtime foundation** (Engine.Core + template)
- Pixel-only template; `MatrixTransform` binding in `SpriteRenderSystem` + preview.
- `ShaderParameterValue` + serializer round-trip (`t2d-serialization-verify`); binder replacing
  reflection `ApplyParameters`; param-signature grouping (with lazy invalidation); white texture
  fallback for unset texture params; `EngineTime`/`EngineScreenSize`.
- Tests: scene YAML round-trip with params/textures, binder unit, grouping helper (extract pure),
  hot reload preserves params.

**P1 — Codegen backend**
- `.shaderfx` service (list/get/open/save/validate + delete with orphan cleanup) in
  `Editor.Backend/Shaders/`; validator; pixel-only emitter; line map; `@juicefx` annotation; temp
  compile service.
- Save gates on compile success; AlphaClip=0 emits no `clip()`.
- Tests: golden emitter output per node, validation matrix, save-gate (broken graph keeps old
  `.fx`), annotation round-trip, temp-compile smoke.

**P2 — JuiceFX tool UI**
- Clone, palette filter, color/texture widgets, preview, code viewer, diagnostics, templates.
- Tests: `BuiltInToolManifestTests` (id/category/geometry), `ToolHeaderAndCommandContractTests`,
  `EditorBackendHostTests` command list, bundle test asserting body/manifest.

**P3 — Inspector parameter editor**
- Metadata parser + `shader.params.*` commands + typed controls + seeding/pruning.
- Tests: annotation parser, command round-trip, seeding/pruning.

**P4 — Lighting & normal-map nodes**
- Normal sample/unpack, N·L, half-Lambert, ambient, light direction/color, screen UV, light map;
  master Lighting/Emission inputs; preview lighting params + debug light map.
- Tests: emitter snippets; manual lit-sprite verification.

**P5 — B5 handoff (separate task, after JuiceFX)**
- Bind `EngineLightMap`; light/normal buffers; normal-map import settings (premultiply!); decide
  whether the light-buffer pass is authored in JuiceFX or stays a built-in engine shader.

## Verification checklist (record results here)

1. New project → JuiceFX Unlit template → save → `.shaderfx` + generated `.fx` + `mgfx` artifact.
2. Assign `JuiceFX/<name>` via picker → sprite renders with correct transform (Gate 0 proof).
3. Inspector param edit → live update; two sprites identical params → one batch; differing → two.
4. Lit template + normal map → directional lighting visibly correct; param changes live.
5. Break graph → save → old `.fx` intact, diagnostics listed, live sprite unaffected.
6. Edit graph → save → preview + live sprite update, params preserved.
7. Sprite without `ShaderComponent` renders unchanged.
8. Hand-written `.fx` with a vertex shader renders correctly via `MatrixTransform` binding.
9. Delete a `.shaderfx` → generated `.fx` removed (or warned), picker stays clean.

## Risks / gotchas

- HLSL uniform initializers may not survive the effect compiler — test in P0/P1; fallback is
  Inspector seeding.
- `ps_3_0` sampler/instruction limits — keep generated code compact; no dynamic loops/int ops.
- Per-param batch splits can multiply batches with many unique materials — documented tradeoff;
  scripts mutating params per frame re-bucket every frame.
- Screen-space light map Y-flip/viewport alignment is a B5 integration detail.
- Normal-map textures: content pipeline premultiplies alpha / color-converts — RGB-only for now;
  preview (`FromStream`) and runtime (ContentManager) can differ for alpha-heavy textures.
- `.shaderfx` under `Assets/` hits the content-build `*` wildcard — verify, exclude if needed.

## Guardrails

- No Engine→editor coupling: codegen/tooling in `Editor.Backend`/`Engine.Frontend.Host`;
  `Engine.Core` receives only generic param/binder/built-in pieces.
- No WinForms changes; `MockGame` untouched. 2D only, DesktopGL first.
- Contract tests: `LiveViewportContractTests.cs` `Begin` strings must not change for P0.
- Serializer change scoped to `ShaderParameterValue`; run scene round-trip tests on a scratch copy
  of a saved project before touching real projects.
- Doc sync (`t2d-doc-sync`) only if explicitly requested after implementation.
