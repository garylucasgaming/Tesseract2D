# 36 — Particle System Plan (Runtime)

Plan for a CPU particle system that fits the existing ECS, YAML scene serialization, curve assets, and shader (JuiceFX) pipeline. Status: **Plan (not implemented)**. Companion doc: the dedicated particles authoring tool is specified separately in [37-particle-tool-plan.md](37-particle-tool-plan.md).

## 1. Objective

Add `ParticleEmitterComponent` + two built-in systems (update, render) so emitters can be added to GameObjects in the scene-graph, simulated in play mode **and** the editor viewport, drawn through the shared `SpriteBatch` with per-emitter blend modes and optional JuiceFX shaders, and serialized to scene YAML with **no new file format and no serialization version bump**.

Unity-parity property surface, mapped onto what the engine already has:

| Unity concept | This design |
|---|---|
| Emission module | `RateOverTime`, burst list, emission shape (Point/Box/Circle/Edge + extents), `MaxParticles` |
| Main module | `StartLifetime`, `StartSpeed`, `StartSize`, `StartRotation`, `StartColor`, randomness constants, `Looping`, `PlayOnAwake`, `SimulationSpace` (Local/World), `GravityModifier` |
| Color/Size/Speed/Rotation over Lifetime | Curve asset references (`.curve`) via `[AssetRef(typeof(Curve))]`, with inline `Curve` fallback |
| Renderer module | `SortingLayer`/`LayerDepth` (same enum/semantics as sprites), `BlendMode` (Alpha/Additive), `TexturePath` |
| Shader | Existing `ShaderComponent` on the same GameObject — joins the sprite effect-group batching; parameters authored in JuiceFX |

## 2. Context & reusable infrastructure (surveyed source anchors)

Everything below exists; the particle system reuses it rather than duplicating:

- **Component base & lifecycle:** `GameComponent` (`Engine/ECS/GameComponent.cs:13`); `AddComponent<T>()` fires `OnComponentAdded` and `MarkContentLoadDirty()` (`Engine/ECS/GameObject.cs:249-273`).
- **Texture loading pattern:** `SpriteComponent.LoadSprite(ContentManager)` resolves a clean relative path via `AssetManager.GetContentRelativePath` then `cm.Load<Texture2D>` (`Engine/ECS/Components/SpriteComponent.cs:260-363`); GPU/runtime fields are `[HideInInspector]` + `[IgnoreAttribute]` and never serialized (:37-45).
- **Asset pickers:** `[AssetRef(typeof(T))]` inspector widget (`Engine/ECS/Attributes/WidgetAttributes.cs:229-237`) — used by `SpriteComponent.TexturePath` (:48) and available for texture and curve references.
- **System base & registration:** `GameSystem` with `UsedInEditor`, `UpdatePolicy`, virtual `Render` (`Engine/ECS/GameSystem.cs:14-48`); `SystemsManager` ctor hardcodes registration order, `AddSystem` rejects duplicates and warm-caches (`Engine/ECS/Managers/SystemsManager.cs:120-327`). Update is gated by `!playModeActive && !UsedInEditor` (:419, :620, :686); **Render always runs** (:457, :490, :526-529).
- **Sprite render batching:** `SpriteRenderSystem` hooks components into an ordered list sorted by `SortingLayer` (`Engine/ECS/Systems/SpriteRenderSystem.cs:179`), groups by effect into `EffectGroup` (`:531-553`), re-`Begin`s per group via `SpriteBatchState.Begin(sb, effect)` (`:333, :393`), applies `MatrixTransform` to declared custom vertex-shader effects (`:494-511`), and uses a shared 1×1 white fallback for unset texture parameters (:513-529).
- **Shader binding:** `ShaderComponent` is an `IAssetUser` with an `[AssetRef(typeof(Effect))]` path + explicit typed `ShaderParameterValue` parameters bound by `ShaderParameterBinder` (`Engine/ECS/Components/ShaderComponent.cs:25-84`, `Engine/ECS/Systems/ShaderParameterBinder.cs:105, 209-241`). JuiceFX (`Editor.Backend/Shaders/JuiceFxCommands.cs:33-63`) compiles graphs to `Effects/JuiceFX/<name>.fx` consumed via `ShaderComponent.EffectPath`.
- **Curves:** `Curve`/`CurveKeyframe` with O(key) eval (`Engine/Runtime/Curve.cs:25-40`), serialized by `CurveSerializer` (`Engine/Serialization/CurveSerializer.cs:16-41`); `.curve` is already a raw-copied asset extension (`Engine/Runtime/RawAssetExtensions.cs:28-42`). Per-frame curve sampling precedent: `CurveTweenSystem` (`Engine/ECS/Systems/CurveTweenSystem.cs:13`).
- **Noise (turbulence):** pooled FastNoiseLite wrappers (`Engine/Noise/Noise.cs:40-86`).
- **Serialization is reflection-based, no registry:** `ComponentSerializer.ExportComponent/ImportComponent` walk attributed members honoring `IgnoreAttribute` (`Engine/Serialization/ComponentSerializer.cs:139, 342`); components are keyed by type short name and resolved via `TypeResolver.FindType(typeName, typeof(GameComponent), contextAssembly)` + `Activator` (`Engine/Serialization/GameObjectSerializer.cs:77-96`). New concrete `GameComponent` subtypes appear in the React inspector automatically (`Editor.Backend/Scenes/EditorSceneSession.cs:368-383`, `Editor.Backend/Properties/PropertySchemaService.cs:41, 515`).
- **Known gap:** no shared `Random` helper exists in `Engine/**` — the pool brings its own internal static `Random` (commented as a future shared-utility candidate).

## 3. Design

### 3.1 `ParticleEmitterComponent` — `Engine/ECS/Components/ParticleEmitterComponent.cs` (new)

`GameComponent` subclass; pure authoring data. Plain public properties with inspector attributes following `SpriteComponent` conventions. Live particle state is **never** on the component — it lives in the update system's pool, so scene save/load never sees simulation state and enable/disable/stop is pool clearing.

Property surface (all reflection-serializable types):

- **Emission:** `RateOverTime` (float), `Bursts` (list of `{Time, Count}` structs), `EmissionShape` enum (`Point/Box/Circle/Edge`) + `ShapeExtents` (Vector2), `MaxParticles` (int, hard cap per emitter).
- **Start properties + randomness:** `StartLifetime`, `StartSpeed`, `StartSize`, `StartRotation`, `StartColor` (Color), each paired with a 0–1 `…Randomness` scalar where Unity has one.
- **Over-lifetime curve references:** `SizeCurvePath`, `SpeedCurvePath`, `RotationCurvePath`, `ColorCurvePath`, `GravityCurvePath` — `[AssetRef(typeof(Curve))]` strings (empty = disabled), loaded via the curve asset path; inline `Curve` objects on the component are out of scope for Alpha (curve assets cover it).
- **Behavior:** `Looping` (bool), `PlayOnAwake` (bool), `SimulationSpace` enum (Local/World), `GravityModifier` (float), `TurbulenceStrength` (float; 0 disables noise sampling), `BlendMode` enum (Alpha/Additive).
- **Renderer:** `TexturePath` (`[AssetRef(typeof(Texture2D))]`, empty = 1×1 white fallback), `SortingLayer`/`DrawLayer` (same enum as `SpriteComponent`), `LayerDepth` (float 0–1).
- **Runtime-only (ignored):** loaded `Texture2D`, `isTextureLoaded`, playing/time bookkeeping — `[HideInInspector]` + `[IgnoreAttribute]`, rebuilt via `MarkContentLoadDirty()` on path setters (the `SpriteComponent` rule).

### 3.2 `ParticleUpdateSystem : GameSystem` — `Engine/ECS/Systems/ParticleUpdateSystem.cs` (new)

- Query: `Has<ParticleEmitterComponent>().And<TransformComponent>()` (fluent builder, `Engine/ECS/Query.cs:9-105`).
- Registered in the gameplay band next to `LifetimeSystem` (`SystemsManager.cs:254-258`), before the UI band and `ScriptComponentSystem`.
- Owns a pooled **struct-of-arrays** particle store (position, velocity, age, lifetime, size, rotation, color) keyed per emitter entity. Compaction is swap-with-tail; no per-frame allocations.
- Per frame: emission (rate accumulator + burst schedule, honoring `Looping`), integration (gravity sampled from `GravityCurve`, turbulence via pooled noise when enabled), per-particle curve sampling for size/speed/rotation/color at `age/lifetime`, local-vs-world simulation space, pool grow up to `MaxParticles`, and pool clearing when a component is disabled/destroyed or `PlayOnAwake` is off until first enable.

### 3.3 `ParticleRenderSystem : GameSystem` — `Engine/ECS/Systems/ParticleRenderSystem.cs` (new)

- Query: `Has<ParticleEmitterComponent>().And<TransformComponent>().Not<UIElementComponent>()`.
- Registered immediately after the `SpriteRenderSystem`/`LightingSystem` band (`SystemsManager.cs:182-196`) so particles draw with the same shared batch and layer ordering.
- Draws live pool state through the shared host `SpriteBatch`, mirroring the `SpriteRenderSystem` discipline:
  - Group emitters by **(blend mode, effect)**; re-`Begin` per group via `SpriteBatchState.Begin(sb, effect)` (`:333, :393`).
  - **Shader support is composition:** a `ShaderComponent` on the same GameObject opts that emitter's group into its Effect; parameter binding goes through the existing `ShaderParameterBinder`, and declared `MatrixTransform` vertex-shader effects get the same orthographic-projection treatment (`:494-511`) so JuiceFX-authored vertex shaders work on particle batches. Per-instance shader data (true GPU instancing) is out of scope; per-group parameters follow the sprite group semantics (first emitter's parameters drive the batch, `EffectGroup` :546-550).
  - Unset `TexturePath` draws the shared 1×1 white fallback (:513-529).
- Depth/layering via the emitter's `SortingLayer`/`LayerDepth`.

**Editor preview:** both systems set `UsedInEditor = true` (precedent: `SpriteRenderSystem` :66) — particles simulate and draw live in the editor viewport, which also gives the Plan B tool its preview for free.

## 4. File formats

- **Scene YAML:** no new format. The component serializes automatically by reflection (`ComponentSerializer`), keyed as `ParticleEmitterComponent`, resolved by `TypeResolver` on load. Old builds warn-and-skip the unknown component (forward-compatible); current builds load old projects unchanged. **No `SerializationVersion` bump** (v1 semantics unchanged, `Engine/Serialization/SerializationVersion.cs:14`).
- **Curves:** `.curve` assets are already raw-copied (`RawAssetExtensions.cs:28-42`); curve references ride the existing asset pipeline.
- **No new raw asset extension** and no manifest/schema change in this plan. Preset emitters (fire/smoke/sparks libraries) are deferred to [37-particle-tool-plan.md](37-particle-tool-plan.md).

## 5. Milestones (each compiles and is testable)

1. **M1 — Component + serialization:** `ParticleEmitterComponent` with full property surface and inspector attributes; YAML round-trip passes.
2. **M2 — Update system:** pool + emission + integration + curve sampling; registered next to `LifetimeSystem`; unit tests for emission/burst/compaction/max-particles and curve sampling at t=0/1.
3. **M3 — Render system:** texture loading, blend-mode/effect grouping, layering, editor preview (`UsedInEditor = true`); manual smoke in the React live viewport.
4. **M4 — Shader integration:** `ShaderComponent`-on-emitter grouping + `ShaderParameterBinder` routing + `MatrixTransform` path; verified against a JuiceFX-authored effect.
5. **M5 — Turbulence + polish:** noise-based turbulence, local/world space edge cases, stop/replay on enable toggles.

## 6. Verification

- Build `Engine` + affected `.csproj` individually with .NET 8 (never the full solution; see [00-status-and-scope.md](00-status-and-scope.md)).
- `Engine.Tests` additions: emitter component YAML round-trip (reflection export/import), pool lifecycle unit tests, registration-presence smoke for both systems.
- Destructive round-trip only on scratch copies of saved projects under `D:\GameDevelopment\TestFolderEngine\TestProject\` (back up first per repo rules); `HierarchyTest.scene` is stale JSON and not format authority.
- Doc sync is opt-in (`t2d-doc-sync`) and out of scope unless requested.

## See also

[37-particle-tool-plan.md](37-particle-tool-plan.md) · [02-ecs.md](02-ecs.md) · [03-projects-and-serialization.md](03-projects-and-serialization.md) · [16-inspector-attributes.md](16-inspector-attributes.md) · [00-status-and-scope.md](00-status-and-scope.md)
