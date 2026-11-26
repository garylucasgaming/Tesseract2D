# 14 — Alpha v1 TODO

**Status:** `Active`. This is the working queue for Alpha v1. It replaces the archived [11 — Engine Health TODO](11-health-todo.md); scope and rationale remain in [12 — Future Roadmap](12-future-roadmap.md).

The hardening pass is closed: P0-1 through P0-10, P1-1 through P1-10, P2-1 through P2-5, and P3-1 through P3-3 are complete. Remaining health items were carried forward here or into the roadmap, not left as open hardening work. See [11-health-todo.md](11-health-todo.md) for the archive index and [archive/11-health-todo.md](archive/11-health-todo.md) for the historical checklist.

## How to use this list

- Each item carries a roadmap phase and Alpha exit criterion ID from [12-future-roadmap.md §2](12-future-roadmap.md).
- Checkboxes are the active todo state. Do not add items here unless they are needed for an Alpha phase or exit criterion.
- Engine/runtime refactors without an Alpha acceptance criterion stay in [13-refactor-todo.md](13-refactor-todo.md).
- WinForms is frozen. Do not add features to it; carry requirements forward to the new host.
- DesktopGL is the only Alpha platform target. Mobile, Web, Multiplatform, GISM, 3D, networking, Lua, and localization-as-a-new-feature stay out of scope.

## Current baseline

- Core decoupling, per-session state, and the shared frame loop are landed: `IEngineContext`/`EngineContext` (`Engine/Runtime/EngineContext.cs:13-43`, `:48-86`), `SessionGlobals` (`Engine/Runtime/SessionGlobals.cs:11-41`), and `GameHost` (`Engine/Runtime/GameHost.cs:295-326`, `:340-349`).
- Canonical gameplay script paths are landed via `ProjectPaths` (`Engine/Runtime/ProjectPaths.cs:12-43`) and manifest-overridable through `ProjectLayout` (`Engine/Runtime/ProjectLayout.cs:95-112`).
- CI builds four maintained targets; the local test suite currently runs 107 xUnit facts (`scripts/build.ps1:23-50`, `.github/workflows/ci.yml:7-29`, `Engine.Tests/ManifestSceneLoadingTests.cs:9-316`, `Engine.Tests/TypeResolverTests.cs:14-158`).
- Project manifest v1 is the Alpha config backbone: versioned DTOs (`Engine/Serialization/ProjectManifest.cs:9-98`), shared JSON reader/writer (`Engine/Serialization/ProjectManifestSerializer.cs:13-67`), and manifest-aware path resolution (`Engine/Runtime/ProjectLayout.cs:12-234`).
- Additive scenes are host-owned: `GameHost` loads registered scenes from a manifest and controls activation (`Engine/Runtime/GameHost.cs:130-189`, `:191-225`), while `SceneManager` is an instance registry with load-ordered active scenes (`Engine/Runtime/SceneManager.cs:15-192`). Serialized disk-loading methods were removed from `SceneManager`; disk loading stays in `GameHost` (`Engine/Runtime/GameHost.cs:99-122`).
- There is no new editor backend contract yet; see [08-react-editor-boundary.md](08-react-editor-boundary.md).

## Active queue

### [x] T1 — Phase 2: project config v1

**Criterion:** A1, A2, A4. **Status:** landed; editor/runtime wiring and saved fixtures updated.

- Versioned DTOs define quality tier, graphics-backend selector, editor preferences, registered scenes + startup scene, content roots, and target platform; `Normalize()` repairs null/blank collections and scalars (`Engine/Serialization/ProjectManifest.cs:9-98`).
- `{}` manifests still load with defaults, and explicit null/blank scalars are normalized; stale versions warn and future versions throw through `ProjectManifestSerializer`/`SerializationVersion` (`Engine/Serialization/ProjectManifestSerializer.cs:30-49`, `Engine.Tests/ProjectManifestSerializerTests.cs:21-104`).
- Decision recorded: **no migration hook in Alpha**. Version validation exists (`Engine/Serialization/SerializationVersion.cs:12-22`); stale versions warn and future versions throw instead of being transformed.
- Editor and runtime resolve content, scenes, scripts, databases, and gameplay output through the same manifest-aware `ProjectLayout`/`EngineContext` path, with `ProjectPaths` conventions as fallback (`Engine/Runtime/EngineContext.cs:67-93`, `Engine/Runtime/ProjectLayout.cs:24-224`).
- Acceptance evidence: new projects register `Main.scene` as the startup scene (`Engine/Serialization/ProjectManifest.cs:100-118`), the WinForms bridge mounts the shared reader (`Editor/Services/EditorContextManager.cs:91-123`), DesktopGL boots registered scenes (`Engine.Desktop/Game1.cs:45-105`), and saved projects plus the portable fixture are v1 manifests.

### [x] T2 — Phase 3: additive scene runtime

**Criterion:** A3. **Status:** landed; `IsPersistent` remains intentionally inert.

- `GameHost` owns the scene set through an injected `SceneManager` and exposes disk-backed named loading (`Engine/Runtime/GameHost.cs:44-65`, `:84-122`).
- `SceneManager` is an instance registry with duplicate guards, source paths/database references, load-order ordered active scenes, and activate/deactivate/unload/clear (`Engine/Runtime/SceneManager.cs:15-141`, `:186-192`).
- Decision recorded: **host-level disk loading owns serialized scenes**. `GameHost.LoadManifestScenes` calls `SceneSerializer.LoadScene`; the old `SceneManager.LoadScene`/`PreLoadScene` TODO methods were removed rather than wired (`Engine/Runtime/GameHost.cs:99-189`).
- Manager lifecycle tracks initialized/shut-down managers per scene; deactivation and unload shut down managers, host shutdown shuts down all registered scenes, and `IsPersistent` has no special behavior (`Engine/Runtime/SceneManager.cs:143-184`, `Engine/Runtime/GameHost.cs:295-349`).
- Acceptance evidence: multiple active scenes update/render in load order and deactivation/reactivation are covered by `Engine.Tests/HeadlessHostTests.cs:53-140`; manifest registration, startup selection, custom scenes roots, rooted-path rejection, null tolerance, invalid-startup validation, and scene-set replacement are covered by `Engine.Tests/ManifestSceneLoadingTests.cs:9-316`.

### [ ] T3 — Phase 5: new editor host foundation

**Criterion:** A6; absorbs former P2-6 and P3-5. **Status:** foundation implemented (`Experimental`, final visual confirmation pending); editor backend contract still not started.

- **Landed foundation:** `Engine.Frontend/` launches a Photino/React shell with mock panels and a separate owner-linked MonoGame DesktopGL viewport that follows the reserved slot (`Engine.Frontend/README.md:1-10`, `Engine.Frontend/Program.cs:9-50`, `Engine.Frontend/Shell/PhotinoShell.cs:71-125`). Theme tokens are shared by CSS and MonoGame through `Engine.Frontend/theme/theme.json` and `Engine.Frontend/tools/generate-theme.mjs`. This is isolated from `Engine.Core`, tools, and WinForms; it is not an editor API.
- Build the remaining JS↔.NET command/event bridge, session model, and backend services described in [08-react-editor-boundary.md](08-react-editor-boundary.md).
- Implement command-level transactions and dirty events from former P2-6. Do not reproduce the WinForms direct `_needsToBeSaved = false` write.
- Build the tool framework foundation from [2026-11-25-react-editor-tool-framework-design.md](superpowers/specs/2026-11-25-react-editor-tool-framework-design.md): command metadata/`command.describe`, tool registry/discovery, deterministic override rules, declarative view renderer, and the Create Tool wizard.
- Reserve the tier-3 backend-command ABI in manifests and metadata only. Do not load third-party handler assemblies in Alpha; report unavailable commands with a readable error.
- Validate whether `MockGame` can be replaced by a native `Game`-derived viewport host; do not delete or wire behavior into the sentinel until validated.
- Decide former P3-5: retire non-DesktopGL stubs from the main solution surface or leave them explicitly template-level and excluded from Alpha acceptance/CI.
- Acceptance: the backend contract is callable from the React host without reaching into WinForms or engine statics, and mutations flow through commands that emit dirty state once.

### [ ] T4 — Phase 4: core 2D subsystems

**Criterion:** supports A1/A2 and Phase 6 tools. **Status:** not tracked as a completed phase.

- Implement or explicitly scope the runtime subsystems named by the roadmap Phase 4: audio, animation, particles, prefabs, and runtime camera.
- Treat prefab support as real work: the WinForms menu items are stubs (`Editor/Form1.SceneHierarchy.cs:37-47`).
- Preserve the existing UI rule from [12-future-roadmap.md §3.2](12-future-roadmap.md): UI stays in the engine's scene world.
- Decide the deferred collision-callback signature from former P1-10 before Alpha; implementation detail is in [13-refactor-todo.md §2A](13-refactor-todo.md).
- Acceptance: each subsystem has a usable runtime path and a source-derived doc entry before the corresponding editor tool is built.

### [ ] T5 — Phase 6: editor parity and tools

**Criterion:** A9; absorbs former P2-7. **Status:** not started.

- Build hierarchy/inspector/undo-redo, viewport selection and gizmos, `UsedInEditor` play-mode gating, and entity inspection in the new host.
- Port the semantics of `GameEvent` wiring, not the WinForms `PropertyGrid` private reflection. Former P2-7 becomes a backend property-schema service.
- Add input action mapping, tilemap parity and auto-tiling, sprite sheet slicing, basic animation and particle tools, assets browser, CSV↔database round-trip, mod folder convention, and UI usability/scene-data binding.
- Build the built-in tools on the [tool framework](superpowers/specs/2026-11-25-react-editor-tool-framework-design.md) so they are copyable examples: database viewer, tilemap editor, console/log viewer, assets browser, and hierarchy/inspector surfaces where appropriate. Do not give built-ins private backend paths.
- Acceptance: the React host reaches the WinForms capability list in [12-future-roadmap.md §2 A9](12-future-roadmap.md) without depending on WinForms internals, and a project-local tool can override a built-in by id.

### [ ] T6 — Phase 7: debug overlays

**Criterion:** supports A8/A9 acceptance. **Status:** not started.

- FPS and frame/system timings.
- Physics debug draw using the existing Aether diagnostics dependency.
- Entity/scene stats, especially per active scene.
- Runtime log console.
- Grid/tile info: cursor tile coordinates, active map, layer order.
- Camera bounds and quality-tier readout.
- Acceptance: all six overlays are available in the new host and are documented in [12-future-roadmap.md §4 Phase 7](12-future-roadmap.md).

### [ ] T7 — Phase 8: content and alpha gate

**Criterion:** A1, A2, A5, A8; absorbs former P3-6. **Status:** partial — build/CI landed, acceptance open.

- Validate A5 against the author's dev-branch content pipeline: adding an asset must require no manual `.mgcb` bookkeeping.
- Carry former P3-6 here as validation, not blind repair. Validate stale `BuildContent.targets` tokens, `ContentOutPut`, empty `.mgcb` manifests, and path mismatches against the authoritative workflow; prefer deleting dead config.
- Apply the former P3-5 decision from T3: remove non-DesktopGL stubs from the Alpha solution surface or leave them explicitly template-level and excluded from Alpha acceptance/CI.
- Extend CI only when a new editor smoke path exists; current CI covers four maintained targets and the 107-fact suite.
- Complete the end-to-end run for A1/A2: create/open/edit/save a project, build DesktopGL, and launch outside the editor with scenes, databases, and content loaded.
- Complete the manual GUI checks that were left as rulings in the previous pass: WinForms `Fonts` load, DesktopGL window launch/visual confirmation, and live watcher smoke where applicable to the new host.
- Acceptance: every Alpha exit criterion in [12-future-roadmap.md §2](12-future-roadmap.md) has evidence, and source/docs are synchronized.

## Deferred from this TODO

| Item | Reason |
|---|---|
| Mobile/iOS/Android host completion | Alpha is DesktopGL only; stubs handled by T3 decision and T7 cleanup. |
| Web/Multiplatform internals | Isolated KNI experiments with no `Engine.Core` reference. |
| GISM | Abandoned experiment; do not touch. |
| `MockGame` behavior | Sentinel for the external dev-branch builder; T3 only validates replacement. |
| Serialization format rewrite / migration implementation | T1 records the decision; implementation only if Alpha acceptance requires it. |
| Performance refactors and query planner | Tracked in [13-refactor-todo.md](13-refactor-todo.md); measure first. |
| 3D, networking, Lua, Vulkan/other backends, localization-as-a-new-feature | Explicitly out of scope in [12-future-roadmap.md](12-future-roadmap.md). |

## Suggested order

1. ~~**T1 Phase 2** — unlocks scene lists, startup scene, content roots, and host config.~~ Landed.
2. ~~**T2 Phase 3** — turns the scene runtime into the host-owned additive model.~~ Landed.
3. **T3 Phase 5** — creates the editor backend contract that absorbs command/dirty work.
4. **T4 Phase 4** — can overlap after T1, before the matching tools in T5.
5. **T5 Phase 6** — editor parity and tools.
6. **T6 Phase 7** — debug overlays.
7. **T7 Phase 8** — content and alpha acceptance gate.

## See also

- [12-future-roadmap.md](12-future-roadmap.md) — phases, scope decisions, and exit criteria
- [13-refactor-todo.md](13-refactor-todo.md) — non-scheduled refactor candidates
- [11-health-todo.md](11-health-todo.md) — archive index for the closed hardening pass
- [archive/11-health-todo.md](archive/11-health-todo.md) — historical checklist and verification asset inventory
