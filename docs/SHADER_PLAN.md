# B4 Prerequisites — Shader FX (.fx → mgfx) Implementation Plan

**Source item:** B4 in `docs/15-beta-todo.md:16` — `.fx` → `mgfx` via dev-branch Content Pipeline (never spawn `mgfxc` from editor), shader preview viewport, node graph compiling to pipeline effects.

**Scope of this plan:** B4 *prerequisites only* — content pipeline, runtime consumption, editor integration, preview tool, hot reload. The **Shader Forge node graph** is planned separately once the B2 shared node-graph framework exists (B-series phasing decision, `docs/15-beta-todo.md:25`).

**Reference model:** the `.spritefont` font pipeline. Same authoring model (raw text file from a template), same build path (dev-branch `DynamicBuilder`), same inspector plumbing (`referenceKind`).

## Locked decisions (2026-12-05 discussion)

1. **Scope:** prerequisites only; Shader Forge later, after B2.
2. **Authoring:** raw `.fx` source text; template-based creation; no shader editor UI (a shader/font text tool comes later).
3. **Pipeline:** dev-branch `DynamicBuilder` wildcard matching → `EffectImporter`/`EffectProcessor`, compiled with **defaults only** (no `Defines`/`DebugMode` configurability).
4. **Runtime consumption:** `ShaderComponent` — one effect per component, **per-batch parameters** (one uniform set per effect per frame).
5. **Multi-shader per sprite:** **none — no chaining.** Users implement uber/monolithic shaders that combine the effects they want. No render-target chain in this task (RT machinery belongs to B5).
6. **Parameters in Inspector:** via real B1 `[Editor*]` attributes on `ShaderComponent`, surfaced by `PropertySchemaService`.
7. **Asset references:** new `referenceKind: "effect"` mirroring the `spriteFont` plumbing.
8. **Preview:** new built-in React tool in `Engine.Frontend/tools/builtins/`; quad + swappable inputs. (Implemented as the 20th built-in; this plan's "13th" predated the 2026 tool expansions.)
9. **Hot reload:** `.fx` change → rebuild → live `Effect` swap in **preview tool and live scene**.
10. **Verification:** manual only (documented checklist), gated by an up-front pipeline spike.
11. **WinForms:** no work. WinForms is deprecated/being removed — all editor-side work targets `Editor.Backend` + React host.

## Pipeline claim to verify (Phase 0 gate)

Per MonoGame docs: any `.fx` inside the assets directory is automatically matched to `EffectImporter` + `EffectProcessor` under wildcard rules like `content.Include<WildcardRule>("*")` — same mechanism the font flow relies on. This comes from general MonoGame documentation, not from a verified run of *our* dev-branch build, so **Phase 0 is a hard gate**: if the dev-branch `EffectProcessor` shells out to `mgfxc` in a way that violates the "never spawn `mgfxc` from editor" rule, or fails to compile on DesktopGL, stop and replan.

## Font-pipeline anchors to mirror

| Concern | Font anchor | Shader equivalent |
| --- | --- | --- |
| Asset type registry | `AssetType.Font` → `.spritefont` → `Fonts/` (`Engine/Utilities/AssetManager.cs:9-34`) | `AssetType.Effect` **already exists** (`.fx`, `Effects/`) |
| Build rule | `*.spritefont` named `WildcardRule` (`Engine.Content/Builder/DynamicBuilder.cs:36`) | explicit `*.fx` rule (verify the generic `*` rule names assets correctly first) |
| Template | `Editor/Templates/.spritefont/Font.spritefont` + registry in `Editor.Backend/Files/ProjectFileCommands.cs:690-790` | `.fx` template in the same registry |
| Text-asset recognition | extension allowlist `ProjectFileCommands.cs:658` | add `.fx` |
| Inspector reference | `referenceKind: "spriteFont"` (`Editor.Backend/Properties/PropertySchemaService.cs:415, 798-807`) + `Editor/PropertyWrappers/SpriteFontReferenceConverter.cs` | `referenceKind: "effect"` + converter (new file in the React-side property path, not WinForms) |
| Asset key listing | `AssetManager.GetAvailableKeys` (`Engine/Utilities/AssetManager.cs:57-85`) | works as-is for `AssetType.Effect` |

## Runtime anchors & constraints

- `SpriteRenderSystem` holds `_hookedComponents`, sorts by `SortingLayer`, and draws each sprite into an **already-open** SpriteBatch (`Engine/ECS/Systems/SpriteRenderSystem.cs:73-140`). Nothing in `Engine/` calls `Begin`/`End`.
- Batch ownership lives in the hosts: `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:84-126`, `Engine.Frontend/Viewport/FrontendGame.cs:499`, `Engine.Desktop.Host/MonoGameFrameRenderer.cs:66-73`.
- `Engine.Frontend.Tests/LiveViewportContractTests.cs:149-174` asserts the exact `Begin` source strings — **must be updated in the same change** as any batch-ownership refactor (AGENTS.md contract rule).
- Per-effect batching therefore requires restructuring who owns `Begin(effect:)`: either the scene render passes effect groups up to the host, or `SpriteRenderSystem` takes ownership of per-group `Begin/End` (keeping sampler/blend state identical to the host's current state, e.g. `PointClamp`). Decide during implementation; both touch the contract tests.

## Phases

### Phase 0 — Spike (hard gate)
- Add one minimal 2D `.fx` (texture sampler + tint) to a scratch project's `Assets/Effects/`, run the existing auto content build (`EditorContentBuildService.cs:45-127` path), confirm an `mgfx` artifact is produced and `ContentManager.Load<Effect>` succeeds through `AssetManager.GetContentRelativePath` (`Engine/Utilities/AssetManager.cs:92-100`).
- **If this fails:** stop, diagnose whether the dev-branch `EffectProcessor` shells out internally, and replan before any other phase.

### Phase 1 — Content pipeline parity
- Verify the generic `*` wildcard produces correct asset keys for `.fx`; if not, add an explicit named rule mirroring the `.spritefont` rule (`DynamicBuilder.cs:36`).
- Add `.fx` to the text-asset allowlist (`ProjectFileCommands.cs:658`).
- Ship default template: 2D sprite-effect stub (texture sampler, tint, two demo-friendly params) as `Editor/Templates/.fx/Effect.fx`, registered in the template system like `Font.spritefont`.
- Later (noted, out of scope): engine ships a built-in shader suite.

### Phase 2 — Runtime consumption
- `ShaderComponent` in `Engine.Core` ECS components: `Effect` asset reference + parameter set, decorated with B1 `[Editor*]` attributes.
- Load the effect via the existing `AssetManager` effect path; resolve parameters per frame (per-batch).
- Effect batching: group `SpriteRenderSystem` sprites by assigned effect; settle `Begin(effect:)` ownership (host-driven groups vs. system-owned batches) with sampler/blend parity; update `LiveViewportContractTests.cs` in the same change.
- Explicitly **no chaining**: document the uber-shader convention in the B4 todo item text (doc sync is opt-in; no doc pass unless requested).
- Scene YAML round-trip of `ShaderComponent` (asset key + params) must be verified when implementing — this touches serialization, so use the `t2d-serialization-verify` skill during that phase.

### Phase 3 — Editor integration (React + Editor.Backend)
- New `referenceKind: "effect"` in `PropertySchemaService` (mirror `spriteFont` at `:415` and `:798-807`), asset-picker listing via `AssetManager.GetAvailableKeys(AssetType.Effect)`.
- ShaderComponent instance data (effect key + parameter values) rendered in the Inspector through the existing schema/DTO path.
- New converter in the React-side property path (equivalent of `SpriteFontReferenceConverter`, placed outside deprecated WinForms `Editor/`).

### Phase 4 — Preview tool (built-in)
- New tool manifest + React body in `Engine.Frontend/tools/builtins/`, following the existing tool/command/event pattern; new typed commands (open preview, set inputs) and a `ProjectFilesChanged`-style reload event where needed.
- Preview content: fullscreen quad running the effect over a built-in checker/gradient, with optional user texture/sprite input slots.
- Hot reload: `.fx` change → content rebuild via the existing build service → swap the live `Effect` instance in the preview **and** the running scene, preserving current parameter values.

### Phase 5 — Verification (manual checklist, recorded in the B4 item)
1. New project → add `.fx` via template → project builds, `mgfx` artifact appears.
2. Add `ShaderComponent` to a sprite → assign effect via picker → set params in Inspector → run simulation → sprite renders with effect.
3. Two sprites, same effect, shared params → single batch (verify no per-sprite behavior expected).
4. Edit `.fx` on disk → preview and live scene hot-reload; parameter values preserved.
5. A sprite with no `ShaderComponent` renders unchanged (regression check).

## Open risks
- **Pipeline behavior unverified** until Phase 0 (dev-branch `EffectProcessor` may shell out or fail on DesktopGL).
- **Batch-ownership refactor** touches host render paths asserted verbatim by contract tests.
- **Serialization** of the new component must survive YAML round-trip; scratch copies of saved projects under `D:\GameDevelopment\TestFolderEngine\TestProject\` for destructive tests.
- **Preview tool** adds a new command/event surface that must register consistently with `tools.list`.
- UI sprites (`isUI`, `UIRenderSystem`) are out of scope for effect application unless trivially free.
