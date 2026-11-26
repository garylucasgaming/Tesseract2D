# 00 — Status & Scope

This engine is a work in progress. This document records what actually exists in the current tree so that readers and agents do not mistake class definitions for working features. Everything here is derived from source; claims are anchored with repo-root-relative paths and line numbers.

**Status:** Working (core, shared host, manifest config, additive scene registry, build script) · Partial (editor/databases/content/DesktopGL GUI verification) · Stub (iOS/Android/Engine.Gameplay hosts) · Experimental (Multiplatform/web, new frontend shell foundation) · Unused/WIP (GISM, several services)

**Scope boundaries:** this is a **2D-only** engine by decision; 3D is explicitly deferred until after full release. Alpha v1.0 targets DesktopGL only. WinForms remains frozen while an isolated Photino/React host foundation exists in `Engine.Frontend/`; that foundation is not yet an editor backend. See [12-future-roadmap.md](12-future-roadmap.md) for the full set of decisions.

## 1. Status legend

| Badge | Meaning |
|---|---|
| `Working` | Functional in the current code path used by the editor |
| `Partial` | Works, but with significant caveats or missing edges |
| `Stub` | Template / `TODO` lifecycle methods; does not bootstrap the engine |
| `Experimental` | Isolated prototype, separate solution, not consumed by the main stack |
| `Unused/WIP` | Present in source but has no call sites or is effectively inert |

## 2. Subsystem status matrix

| Area | Status | Evidence / notes |
|---|---|---|
| ECS object model (`GameObject`, `GameComponent`, `GameScene`) | `Working` | `Engine/ECS/GameObject.cs`, `Engine/ECS/GameScene.cs`; actively used by editor. Component enable/hierarchy registration were normalized by P1-4/P1-7 (`GameObject.cs:99-124`, `:213-250`, `:170-206`), and scene readiness now has one idempotent engine-only path (`GameScene.cs:80-124`, `:126-137`, `:286-289`). Remaining quirks are in [10-known-issues.md](10-known-issues.md). |
| Fluent query API (`Query`, `IComponentQuery`) | `Working` | `Engine/ECS/Query.cs:9-44`; used by every built-in system. |
| Systems & managers | `Partial` | `Engine/ECS/Managers/SystemsManager.cs:43-89` builds seven built-ins. Per-system warm caches reconcile on component add/remove and entity activation changes (`SystemsManager.cs:283-317`, `Engine/ECS/GameScene.cs:85-90`); P1-9 adds explicit context rebinding and a full cache rebuild (`SystemsManager.cs:122-150`, `GameScene.cs:126-137`). Lifecycle edge cases and several update policies remain partial. |
| Frame flow | `Working` | `GameHost` owns input, manager, active-scene update, fixed tick, and render sequence (`Engine/Runtime/GameHost.cs:295-326`). Both the editor (`Editor/MGWindowControl.cs:64`, `:100-129`) and DesktopGL host (`Engine.Desktop/Game1.cs:121-138`) delegate to it. |
| Injectable context and per-session state | `Working` | `IEngineContext`/`EngineContext` with a static compatibility bridge lives in core (`Engine/Runtime/EngineContext.cs:13-43`, `:48-93`); the editor bridge is in `Editor/Services/EditorContextManager.cs:10-17` and delegates to `EngineContext.Current`. `SessionGlobals` owns per-session input, camera, and viewport (`Engine/Runtime/SessionGlobals.cs:11-41`). |
| Physics (Aether wrapper) | `Partial` | `PhysicsManager.PhysicsSpace` + body/collider components. Late spawns, PPM-based transform↔body sync, and late-added colliders work (`Engine/ECS/Systems/PhysicsSystem.cs:75-109`, `:119-173`); collision callbacks still expose only the owner — see [02-ecs.md](02-ecs.md). |
| Project manifest config | `Working` | Version-1 JSON manifest holds rendering, editor preferences, registered scenes + startup scene, and content roots (`Engine/Serialization/ProjectManifest.cs:9-98`). Missing and explicit null/blank members are normalized; editor and runtime share `ProjectManifestSerializer` (`Engine/Serialization/ProjectManifestSerializer.cs:13-67`), and `ProjectLayout` resolves project-relative paths with canonical fallbacks while rejecting rooted scene entries (`Engine/Runtime/ProjectLayout.cs:12-234`). No Alpha migration hook. |
| Serialization (scene/component/database/map YAML) | `Partial` | `Engine/Serialization/` uses YamlDotNet; versioned DTOs reject future formats, while opt-in strict mode checks malformed IDs/types and unresolvable tile rows in the individual loaders (`SerializationVersion.cs:12-22`, `GameObjectSerializer.cs:28-59`, `TileMapSerializer.cs:106-204`, `DatabaseSerializer.cs:98`, `:100-110`, `:125-134`, `:153-158`). Default mode keeps legacy recovery. Unknown fields are still ignored and there is no migration hook. |
| Databases / `DataComponent` | `Partial` | `Engine/Collections/Database.cs`, `Editor/DatabaseViewer.cs`; authoring works, generic component→database references do not serialize reliably. See [04-databases.md](04-databases.md). |
| Custom UI widgets | `Partial` | `Engine/ECS/Components/UI/*`, `Engine/ECS/Systems/UI*.cs`; recently added and still evolving. |
| Tilemaps | `Partial` | `Engine/Gameplay/Map.cs`, `TileMapRenderSystem.cs`; editor tile painting works, and P1-8 round-trips `TileIndexDataDictionary` and rebuilds the derived per-tile grid after load (`Engine/Serialization/TileMapSerializer.cs:57-86`, `:145-200`). Other save/load gaps remain. |
| Editor (WinForms) | `Partial` | `Editor/` is the most complete consumer of the engine; heavy WinForms coupling and fragile `PropertyGrid` internals. |
| Content pipeline | `Partial` | `Engine.Content/Builder/*`; editor-driven build works, but paths and target files contain known errors. See [09-build-and-content.md](09-build-and-content.md). |
| `GameManager` lifecycle hooks | `Partial` | `SceneManager` initializes and updates active managers, tracks initialized/shut-down managers per scene, and shuts down all registered managers at unload/host shutdown (`Engine/Runtime/SceneManager.cs:143-184`, `Engine/Runtime/GameHost.cs:340-349`). `IsPersistent` remains intentionally inert. |
| Scene switching | `Working` for additive runtime; `Partial` overall | `GameHost` loads manifest scenes through `SceneSerializer`, registers them by name, and activates the configured startup scene (`Engine/Runtime/GameHost.cs:81-189`, `:198-225`). `SceneManager` orders active scenes by load order (`Engine/Runtime/SceneManager.cs:107-112`, `:186-192`). Serialized disk-loading methods were removed from `SceneManager`, so disk I/O stays host-owned; runtime asset/content loading in DesktopGL remains open. |
| `GameSpace` | `Unused/WIP` | Project metadata DTO; `ActiveScene` (`Engine/ECS/GameSpace.cs:23-27`) is never assigned. |
| `Engine.Gameplay` | `Stub` | Only `testSystem.cs` (empty) and a project file. |
| Desktop host | `Partial` | `Game1` creates an `EngineContext`, `SessionGlobals`, `GameHost`, and `MonoGameFrameRenderer`; `TESSERACT2D_SCENE` is an explicit override that boots even if the manifest is unreadable, otherwise a manifest under `TESSERACT2D_PROJECT_ROOT` boots registered scenes (`Engine.Desktop/Game1.cs:35-105`). Update/render delegate to the host. GUI visual verification and runtime asset loading remain open. |
| New frontend foundation (`Engine.Frontend`) | `Experimental` | Photino shell and a separate MonoGame DesktopGL viewport run from an isolated project with no `Engine.Core`/`Editor` reference (`Engine.Frontend/Engine.Frontend.csproj:12-15`, `Engine.Frontend/Program.cs:9-50`). React reports the reserved slot in webview-client coordinates (`Engine.Frontend/frontend/src/App.jsx:17-30`); the shell converts it through the native window's client origin and forwards placement/visibility (`Engine.Frontend/Shell/PhotinoShell.cs:72-78`, `:117-129`), while the viewport sizes its GL client to that rectangle (`Engine.Frontend/Viewport/FrontendGame.cs:69-83`). Mock panels only; no engine API, commands, dirty state, tools, or project loading. See [08-react-editor-boundary.md](08-react-editor-boundary.md). |
| iOS / Android hosts | `Stub` | Template `Game1.cs` classes with `TODO` lifecycle methods. |
| Web host (`Engine.Web`) | `Experimental` | KNI/nkast BlazorGL, no `Engine.Core` reference, template game class. |
| Multiplatform tree | `Experimental` | Separate solution, KNI template, shared game assembly named `QueryTestGame`, no engine reference. |
| GISM | `Unused/WIP` | Abandoned markup-language experiment, not in main solution. **Ignore it.** |
| CI / automated tests | `Partial` | `scripts/build.ps1:23-63` builds six maintained targets and runs both xUnit suites with TRX output; `.github/workflows/ci.yml:7-29` runs it on `windows-latest`. The local suites have 107 engine facts (`Engine.Tests/ManifestSceneLoadingTests.cs:9-316`, `Engine.Tests/ProjectManifestSerializerTests.cs:9-200`, `Engine.Tests/HeadlessHostTests.cs:9-208`, `Engine.Tests/TypeResolverTests.cs:14-158`) and 12 frontend facts (`Engine.Frontend.Tests/ThemeTests.cs:5-48`, `Engine.Frontend.Tests/ViewportSlotTests.cs:5-62`, `Engine.Frontend.Tests/ViewportRenderStateTests.cs:5-26`). `Engine.Tests` carries portable fixtures (`Engine.Tests/TestContent/Fonts/README.md:1-27`); saved editor-project integration remains a separate manual check (see [archived verification assets](archive/11-health-todo.md)). |

## 3. Two framework stacks

| Stack | Framework | Projects |
|---|---|---|
| Main | MonoGame 3.8.4.1 (DesktopGL/iOS/Android) + Aether.Physics2D 2.2.0 | `Engine.Core`, `Editor`, `Engine.Content`, `Engine.Desktop`, `Engine.Ios`, `Engine.Android` |
| Experimental | KNI/nkast 4.2.9001 | `Engine.Web`, all of `Engine.Multiplatform` |

**There is no FNA in this repository.** A word-boundary search finds no FNA package or reference. The web/platform experiments use KNI/nkast, which is an XNA-compatible framework, not FNA.

Version drift is real: core/desktop use `3.8.4.1`, the content tool uses `3.8.5-preview.*` (`Engine.Content/Engine.Content.csproj:10`), and KNI projects use `4.2.9001`. See [09-build-and-content.md](09-build-and-content.md).

## 4. Design intent vs. implementation

`Engine/Engine_Manifest.txt` is the closest thing to an architecture manifest. It states the intended design. Several statements are aspirational rather than true today:

| Manifest claim | Reality |
|---|---|
| "The engine is built strictly as a standalone library... knows nothing about the editor and never will" (`:4`) | The concrete `EditorContextManager` has moved to `Editor/Services/EditorContextManager.cs:10-17` and now bridges to `EngineContext.Current`; core uses injected `IEngineContext`/`SessionGlobals` (`Engine/Runtime/EngineContext.cs:13-43`, `Engine/Runtime/SessionGlobals.cs:11-41`). Static bridges remain for frozen WinForms callers. See [01-architecture.md](01-architecture.md). |
| "Platform targets consume the engine library" (`:5`) | `Engine.Web` and all Multiplatform projects have no `Engine.Core` reference. |
| "High-speed component-type buckets" in the query system (`:17`) | `Query` evaluation re-scans entities; buckets exist in `EntityManager` but are used by a different lookup API. System warm caches are separate and now reconcile on entity/component changes. See [02-ecs.md](02-ecs.md). |
| "YAML is used exclusively" (`:26`) | Serializers do use YamlDotNet, but the project manifest is JSON (`Engine/Serialization/ProjectManifest.cs:42-118`), the checked-in `HierarchyTest.scene` sample is stale JSON (`SavedGameProjectData/Content/Scenes/HierarchyTest.scene:1-35`), and a current-format scene fixture exists at `Engine.Tests/TestContent/Fonts/Content/Assets/Scenes/Main.scene:1-8` (`Engine.Tests/TestContent/Fonts/README.md:7-18`). |
| "MonoGame 3.8.5 Preview" (`:21`) | Core uses `3.8.4.1`; only the content tool uses a preview version. |
| "Future global layer: GameWorldManager, SceneManager, InputManager" (`:18`) | `SceneManager` is now a host-owned instance registry, not a global static layer (`Engine/Runtime/SceneManager.cs:15-192`). `GameHost` loads and activates named scenes (`Engine/Runtime/GameHost.cs:81-225`); manager hooks are driven through `SceneManager` (`Engine/Runtime/SceneManager.cs:143-184`), and `IsPersistent` remains inert. See [12-future-roadmap.md §3.7](12-future-roadmap.md). |

Treat the manifest as a statement of direction, and the source as the contract.

## 5. What works today

The one complete, end-to-end path is the **editor-driven development loop**:

```text
Launcher creates/opens project
  → EditorContextManager bridges to EngineContext.Current
  → GameScene + managers created with injected context/session
  → SceneSerializer loads .scene YAML from Content/Assets/Scenes
  → Gameplay assembly compiled and loaded (hot reload on file change)
  → MGWindowControl delegates Update/TickUpdate/Render to GameHost
  → Inspector edits live objects; serializers write YAML back to disk
```

Opening an existing project reads `Content/ProjectManifest.db` through the shared `ProjectManifestSerializer` (`Editor/Tesseract2DLauncher.cs:319-332`, `Editor/Services/EditorContextManager.cs:91-120`), and newly created projects get a version-1 manifest via `Engine/Serialization/ProjectDirectoryFactory.cs:72-74` and `ProjectManifest.CreateInitialManifest` (`Engine/Serialization/ProjectManifest.cs:100-118`). The author's three saved integration projects have also been upgraded from literal `{}` manifests to version 1. See the [archived P0 hardening notes](archive/11-health-todo.md).

See [07-editor-internals.md](07-editor-internals.md) for the editor side and [05-runtime.md](05-runtime.md) for the runtime services involved.

A DesktopGL host boots a `GameScene` through `GameHost`: `TESSERACT2D_SCENE` remains an explicit override that boots without requiring a readable manifest, and otherwise `TESSERACT2D_PROJECT_ROOT` loads registered manifest scenes (`Engine.Desktop/Game1.cs:35-105`). Runtime asset/content loading and visual confirmation remain open; iOS, Android, Web, and `Engine.Gameplay` remain template-level.

## 6. Practical consequences

- If you are **writing game code**, target `Engine.Core` and the editor workflow; DesktopGL can boot registered manifest scenes but runtime asset loading is not yet driven by that manifest, and the other platform hosts are template-level.
- If you are **fixing a bug**, assume the bug is in core or the editor, not in the wrappers.
- If you are **planning the React editor**, read [08-react-editor-boundary.md](08-react-editor-boundary.md): there is no editor API today, so a backend service must be built. The chosen host is a .NET console app with a Photino webview; `Engine.Frontend/` now demonstrates the shell/viewport half only, with no commands or session model — see [12-future-roadmap.md](12-future-roadmap.md).
- If you are **building locally**, run `./scripts/build.ps1` for the six maintained targets and both test suites, or use the repo-root `global.json:1-7` directly (`dotnet --version` resolves to .NET 8.0.428). Mobile directories have nested .NET 9 pins; see [09-build-and-content.md §3](09-build-and-content.md).
- If you are **evaluating the project**, judge it as a prototype with a solid core, not a finished engine.

## See also

- [01-architecture.md](01-architecture.md) — repository map and conventions
- [02-ecs.md](02-ecs.md) — the core object model
- [10-known-issues.md](10-known-issues.md) — detailed gotchas
- [12-future-roadmap.md](12-future-roadmap.md) — Alpha phases and scope decisions
- [14-alpha-todo.md](14-alpha-todo.md) — active Alpha v1 work queue
- [11-health-todo.md](11-health-todo.md) — archived hardening pass
- [React Editor Tool Framework design](superpowers/specs/2026-11-25-react-editor-tool-framework-design.md) — approved design; no tool API exists yet
