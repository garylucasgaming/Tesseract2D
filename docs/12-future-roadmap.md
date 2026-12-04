# 12 — Target Roadmap: Alpha v1, Beta v1, Full Release v1

This is the **only target roadmap**. It lists the major features required to hit each release target. It is not a task queue and it does not use checkbox state.

The current work queue for the next target is [14-alpha-todo.md](14-alpha-todo.md). The closed hardening pass is archived in [11-health-todo.md](11-health-todo.md), and [13-refactor-todo.md](13-refactor-todo.md) is a refactor inventory whose AX4 performance subset is active Alpha work, not simply non-target.

**Status:** Landed prerequisites and React tool set. Injectable context, manifest v1, additive scenes, the shared host loop, CI/build script, hot-reload policy, the Photino/React host foundation, the authoritative WinForms-parity tools, the Preferences native tool window, camera panning landed (right-drag + WASD/Arrows), the input/assets Alpha-closeout tools and editor-only entity icons, tile-type picker sync, bounded tool panels, settings-only sibling reorder, live engine-scene viewport rendering through a backend frame source (`Editor.Backend/Viewport/EditorViewportFrameSource.cs:11-30`, `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`), and automatic backend content build after a successful project open (`Engine.Frontend/Host/EditorBackendHost.cs:244-245`, `:251-298`) are implemented. Alpha v1 is **not yet accepted**: A12 content-pipeline round trip and the end-to-end A1/A2/A5/A8 run remain open; live ECS gating remains staged while the persistent Viewport Tools bar and native selection overlays/draggable gizmos are landed. The author supplied GUI/saved-project visual coverage (themed viewport, gizmos, tool z-order except viewport-click, severity colors, live Preferences, eight-tool layout, other saved projects, and matching pipeline console logs); open items are the viewport-click z-order and Preferences Save placement regressions, EyeDropper/WebView, the Assets import path/content round trip, and AX1–AX4. Source-derived claims are anchored with repo-root-relative paths; author-supplied observations are labelled as such.

## Planning document map

| Document | Role |
|---|---|
| [12-future-roadmap.md](12-future-roadmap.md) | Major features and exit criteria for Alpha v1, Beta v1, Full Release v1, and later ideas. |
| [14-alpha-todo.md](14-alpha-todo.md) | The only active task list for the current target. |
| [15-beta-todo.md](15-beta-todo.md) | The planned Beta v1 task list (B-series). Planning material until Alpha v1 acceptance; becomes the active task list when the target flips. |
| [11-health-todo.md](11-health-todo.md) | Archive index for the finished hardening pass. Do not add active work here. |
| [13-refactor-todo.md](13-refactor-todo.md) | Refactor/optimization inventory; most rows are non-target, but the AX4 performance subset is active Alpha work in [14-alpha-todo.md](14-alpha-todo.md) A17. Not a target checklist. |
| [superpowers/specs/](superpowers/specs/) | Approved designs that explain how selected features are implemented. |

When a target starts, its roadmap features are decomposed into the current TODO. When the target changes, the TODO is replaced or retitled; the roadmap keeps the historical target definition.

## 1. Scope boundaries

These are decisions, not discoveries. They bound the targets.

| Boundary     | Decision                                              | Rationale                                                                                                                                                                                                           |
| ------------ | ----------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Dimension    | **2D only**                                           | The engine is being built for 2D development. 3D is explicitly after full release, not Alpha or Beta.                                                                                                               |
| Platform     | **DesktopGL only at Alpha**                           | Mobile hosts need .NET 9 workloads and are template stubs; Web/Multiplatform are isolated KNI experiments with no `Engine.Core` reference (`00-status-and-scope.md` §3).                                            |
| Editor       | **WinForms stabilized, then frozen**                  | WinForms is the behavioral reference for existing tools, but it is deprecated. The Photino/React host is the successor.                                                                                            |
| Sync         | **No cross-process edit sync**                        | WinForms is legacy, not a peer. The React host owns its own session; reloading a project shows external changes.                                                                                                    |
| Content      | **The author's dev-branch pipeline is authoritative** | Auto-registers new files into the `.mgcb` list and hot-reloads assets; see [09-build-and-content.md §4.4](09-build-and-content.md). Do not spend Alpha time repairing checked-in config that workflow does not use. |
| Localization | **No new feature**                                    | The database system was designed for it; see §3.1.                                                                                                                                                                    |
| Lua          | **Aspirational beyond v1**                            | NLua is referenced (`09-build-and-content.md` §1) but the authoring menu is commented out (`06-authoring-guide.md`). Not needed even for full release.                                                             |
| Networking   | **Full release**                                      | Interesting, but not an Alpha or Beta concern.                                                                                                                                                                      |

## 2. Alpha v1 exit criteria

Alpha is not done until all of these pass.

| ID  | Criterion                                                                                                                                                                                                                                               |
| --- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| A1  | A project can be created, opened, edited, saved, and run end to end without hand-editing files.                                                                                                                                                         |
| A2  | A built DesktopGL game launches outside the editor with scenes, databases, and content loaded.                                                                                                                                                          |
| A3  | Additive scene switching works: named scenes, explicit activate/deactivate/unload, multiple active scenes rendering in a defined order.                                                                                                                 |
| A4  | `ProjectManifest.db` holds real config — quality tiers, graphics-backend selector, editor preferences, scene list + startup scene, content roots + platform — and is read by both editor and runtime. Existing `{}` manifests still load with defaults. |
| A5  | Adding an asset needs no manual `.mgcb` bookkeeping.                                                                                                                                                                                                    |
| A6  | An editor backend contract exists: .NET console host, Photino webview, JS↔.NET message bridge, and DTO/command/event surface.                                                                                                                           |
| A7  | All P0 and P1 hardening items are closed; the checklist is archived in [11-health-todo.md](11-health-todo.md).                                                                                                                                         |
| A8  | Portable sample content is checked in and the docs match source.                                                                                                                                                                                        |
| A9  | The React host has practical parity with the WinForms tools that actually exist, as defined in §4.2. Input action mapping and an assets browser are Alpha closeout items but are not part of this parity claim.                                         |
| AX1 | Basic 2D subsystems and usable React tools/runtime paths for audio, animation, prefabs, and runtime camera are Alpha v1 requirements, explicitly not WinForms parity items ([A14](14-alpha-todo.md)). Gameplay input is the supporting Alpha task ([A20](14-alpha-todo.md)). |
| AX2 | Viewport aspect ratio and project-resolution behavior are defined and verified in the shell/native viewport ([A15](14-alpha-todo.md)).                                                                                                               |
| AX3 | A standalone sprite slicer tool/manifest and commands exist; picker-only slicing is not sufficient ([A16](14-alpha-todo.md)).                                                                                                                        |
| AX4 | Measured performance work and the ECS query planner are complete with baseline/regression evidence ([A17](14-alpha-todo.md)).                                                                                                                        |

## 3. Design rationales and hard-won constraints

These are the things source analysis cannot recover. Read them before proposing an alternative design.

### 3.1 Databases were designed for localization and mass data authoring

According to the project author, the database system has two original goals:

1. **Localization** — store all dialogue and displayed names in databases, then swap the active database per language. This is why databases are first-class data assets rather than an afterthought.
2. **Mass-producing data-driven objects** — a `SwordComponent` holds a `SwordDataComponent` reference by ID/name, so 100 swords are 100 table rows rather than 100 authored assets. This is the intended analogue of Unity ScriptableObjects.

See [04-databases.md](04-databases.md) for the implementation. **Do not propose a separate localization subsystem.** The React database tool is a viewer/editor for these custom data assets, not SQL and not CSV import/export.

### 3.2 UI must live in the engine's own scene world

The author tried both **Gum** (with an embedded Gum editor) and **Avalonia**, and abandoned both for the same reason: each owns its own world, and the engine/editor could not exchange actions or events with that world without a brittle bridge. Getting Gum-layer actions to touch engine game data was "an absolute nightmare."

The current UI is therefore a set of ECS components, following Unity's old UI approach. It is acknowledged as user-unfriendly and complicated, but it has the critical property: **UI components live in the same scene as gameplay data**.

The UI rework must preserve that rule while pursuing three goals:

- **A.** As user-friendly as possible.
- **B.** A genuinely good UI editor.
- **C.** Directly connectable to data in the game scene or world.

### 3.3 Tools are a first-class concern

The author is "really big on tools" — this is why the editor was started in WinForms, where tool creation was familiar. Tools should be **dockable surfaces** in the React host, not detached utilities. The existing basic tilemap editor is the prototype for that pattern. The chosen contract is the [React Editor Tool Framework](superpowers/specs/2026-11-25-react-editor-tool-framework-design.md): built-in tools ship as readable examples, project-local tools use the same format, and a Create Tool wizard lowers the authoring floor.

For Alpha v1, required tools are those that match existing WinForms capabilities, are needed to implement the React replacement, or are explicitly promoted by AX1–AX4 (basic 2D subsystem tools, viewport/project-resolution behavior, standalone slicing, and measured performance work). Anything outside that list is a later target unless it is a clearly better way to deliver the same user-visible behavior.

### 3.4 WinForms is the behavior specification, not the implementation target

Before implementing a React tool, read the WinForms implementation and record exactly what it does: what it shows, which actions it allows, what it saves/serializes, which engine objects it touches, and which quirks should not be copied. Match those semantics by default. A different React implementation is acceptable only when it preserves the same user-visible result and the deviation is recorded with a reason.

### 3.5 Modding mostly works already

Custom systems and managers are discovered from the game project folder, and scenes/databases are YAML. Therefore:

- Custom systems/managers written by anyone can be dropped into a project and used.
- Any game built with the engine can be opened in the engine and edited.
- What is missing is **convention and distribution**, not mechanism: a dedicated mod folder that is auto-discovered with no setup, and later an API for third-party tools. The [React Editor Tool Framework](superpowers/specs/2026-11-25-react-editor-tool-framework-design.md) supplies that convention: built-ins and project-local tools share one manifest format. Tier-3 backend command handlers are a Beta target, not Alpha work.

### 3.6 `GameEvent` wiring already works

`GameEvent` is a field that can be added to any component. The editor's property-wrapper layer resolves the target object → attached component → property/event to listen to. This is real, working WinForms behaviour, and the "crazy magic" in `Editor/PropertyWrappers/` is load-bearing. Porting it to React is parity work, not new design.

### 3.7 The editor is a live game instance

`MonoGame.Forms` runs a live game; scene objects are added at runtime and serialized on save. Pressing *play* removes the block in the update loop that gates systems. `GameSystem.UsedInEditor` defaults to `false` (`Engine/ECS/GameSystem.cs:18`), so systems like Transform opt in to running outside play mode while physics runs only in play mode. The React host's native viewport must preserve this model.

### 3.8 Additive scene and manager runtime are host-owned

Custom `GameManager` subclasses are registered by the editor (`Editor/Form1.cs:1398-1481`, `AddManager` call at `:1451`). `GameHost` owns an injected `SceneManager`, loads registered scenes through `SceneSerializer.LoadScene`, and activates the manifest startup scene (`Engine/Runtime/GameHost.cs:44-65`, `:81-189`). `SceneManager` tracks named, load-ordered active scenes and deduplicates manager `Initialize`/`Shutdown` calls (`Engine/Runtime/SceneManager.cs:15-141`, `:143-184`, `:186-192`). What does **not** work: `GameManager.IsPersistent`, serialized disk loading on `SceneManager` (the methods were removed rather than wired), and runtime asset/content loading in DesktopGL. See [10-known-issues.md](10-known-issues.md).

### 3.9 `MockGame` may be replaceable, but must be validated

A native `Game`-derived viewport host is plausibly what the experimental content builder needs, unlike the `MonoGame.Forms` control that was rejected. Treat any `MockGame` replacement question as external-pipeline validation only, not an Alpha work item or assumption. Do not delete or wire behavior into the sentinel. See [05-runtime.md](05-runtime.md).

## 4. Alpha v1 target

Alpha v1 is a usable 2D DesktopGL engine with a React editor that can do the real work the frozen WinForms editor can do.

### 4.1 Landed baseline

- Injectable context, per-session globals, and the shared host loop (`Engine/Runtime/EngineContext.cs:13-43`, `SessionGlobals.cs:11-41`, `GameHost.cs:297-352`).
- Version-1 project manifest with quality tiers, backend selector, editor preferences, registered scenes/startup scene, content roots, and target platform (`Engine/Serialization/ProjectManifest.cs:9-98`, `ProjectManifestSerializer.cs:13-67`).
- Host-owned additive scenes with activate/deactivate/unload and per-scene manager lifecycle (`Engine/Runtime/GameHost.cs:81-225`, `Engine/Runtime/SceneManager.cs:15-192`).
- New host foundation: Photino webview, React/Vite shell, native MonoGame viewport, typed JS↔.NET command/event bridge, dirty/undo transactions, tool registry/loader, built-in tool commands, and launcher-as-editor shell (`Engine.Frontend/README.md:1-10`, `Engine.Frontend/Host/EditorBackendHost.cs:49-90`).
- Hierarchy/scene navigation subset: scene list/activate, hierarchy refresh, selection, and React Hierarchy tool (`Editor.Backend/Scenes/EditorSceneSession.cs:12-16`, `:30-81`; `Editor.Backend/Scenes/SceneCommands.cs:29-76`; `Editor.Backend/Scenes/HierarchyCommands.cs:29-72`; `Engine.Frontend/frontend/src/components/HierarchyTool.jsx:57-138`, `:194`, `:356-368`, `:499-563`, `:568-690`).
- Narrow-window resize behavior: `300x220` editor floor, Console wrapping, compact CSS, and generated-bundle contract tests (`Engine.Frontend/Shell/ShellOptions.cs:25`, `Engine.Frontend/Shell/LauncherWindow.cs:111`, `Engine.Frontend/frontend/src/styles.css:747-768`, `:1129-1136`, `:1530-1540`, `Engine.Frontend.Tests/ResizeCssTests.cs:10-72`). Bounded tool panels and 4px bottom scroll insets are also landed without changing native floors or density (`:1296-1300`, `:1533-1545`, `:1852-1859`, `:2012-2021`, `:2362-2369`).
- All eleven built-in tool manifests are on disk (`Engine.Frontend/tools/builtins/`, ids in `Editor.Backend/Tools/BuiltInToolIds.cs:7-25` including `preferences`), and the host registers 87 catalog commands plus `command.describe` (88 ids, asserted at `Engine.Frontend.Tests/EditorBackendHostTests.cs`), including editor-only `entity.icon.get`/`entity.icon.set`, `entity.reorder`, non-persistent `theme.preview.set`/`theme.preview.clear`, `viewport.mode.set`, and `transform.translate`/`scale`/`size` (`Engine.Frontend/Host/EditorBackendHost.cs:85-124`, `:130-133`, `Editor.Backend/Settings/SettingsCommands.cs:59-99`, `Editor.Backend/Viewport/ViewportToolModeService.cs:15-54`, `Editor.Backend/Scenes/TransformCommands.cs:14-18`, `Engine.Frontend.Tests/EditorBackendHostTests.cs:100-101`, `:115-116`). Latest recorded suite results (2026-12-01 A21-A26 QoL cycle): Engine.Tests 197/197, Engine.Frontend.Tests 357/357, Editor.Backend.Tests 354/354; earlier recorded totals (112/322/309 and historical 112/300/306) are superseded.
- Per-user frontend theme preferences are landed: normalized `ThemeColors` (`Editor.Backend/Settings/ThemeTokenCatalog.cs:9`, `:42`, `Editor.Backend/Settings/UserSettingsDto.cs:11`), a runtime snapshot over generated defaults (`Engine.Frontend/theme/FrontendThemeState.cs:32`, `:57`, `:101-139`), native viewport reads (`Engine.Frontend/Viewport/FrontendGame.cs:289`, `:342-343`, `:357-358`; `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:52-90`, `:109-110`), and Preferences as a native tool window with shared startup/`SettingsChanged` theme application and fresh full-DTO reload before save (`Engine.Frontend/frontend/src/theme.js:13`, `:33`, `:44`; `Engine.Frontend/frontend/src/components/PreferencesTool.jsx:46-55`, `:85-95`, `:113-131`; `Engine.Frontend/frontend/src/components/EditorShell.jsx:70-75`). The 2026-11-30 pass added read-only `theme.preview.set`/`theme.preview.clear` and `ThemePreviewChanged` for non-persistent drafts (`Editor.Backend/Settings/SettingsCommands.cs:59-99`, `Editor.Backend/Events/EditorEventTypes.cs:20`) plus a custom SV/hue/hex picker with a disabled-by-default EyeDropper fallback (`Engine.Frontend/frontend/src/components/ColorPicker.jsx:12-26`, `:59-69`, `:98-145`; `Engine.Frontend/frontend/package.json:9`). No scene/entity DTO field or manifest schema changed; the only new stable tool id is `preferences`. See the [approved theme design](superpowers/specs/2026-11-29-frontend-theme-preferences-design.md) and [08-react-editor-boundary.md](08-react-editor-boundary.md).
- React tool bodies are landed for Hierarchy (nested tree, drag/drop, context menu, add/rename/reparent/delete, editor-only entity icons, settings-only sibling reorder with an insertion line), Inspector (component add/remove, bounded scrolling with bottom inset, `GameEvent` cascade), Database (selector, inline-only cells with queued commits), Tilemap (nine commands including non-mutating tile selection), Console/FPS, Input Actions (inline binding cells), and Assets (Explorer tree, templates, OS open/reveal, `.scene` activation). The approved [tool-UX follow-up design](superpowers/specs/2026-11-28-react-tool-ux-followups-design.md) records the tile-type sync, panel sizing, and sibling-order decisions. The duplicate `project` tool is removed (`Editor.Backend/Tools/BuiltInToolIds.cs:7-25`, `Engine.Frontend/frontend/src/components/ToolHost.jsx:3-20`); see §4.2 and [14-alpha-todo.md](14-alpha-todo.md) for evidence and caveats.

- The 2026-11-29 viewport/tools pass landed the persistent `Viewport Tools bar` (`Engine.Frontend/frontend/src/components/EditorShell.jsx:14-32`, `:266-300`) and native `selection overlays and draggable gizmos` (`Editor.Backend/Viewport/EditorViewportFrame.cs:11-18`, `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:141-168`, `Engine.Frontend/Viewport/ViewportGizmoController.cs:133-170`, `Engine.Frontend/Program.cs:63-100`). Play saves the canonical scene and Stop reloads it (`Editor.Backend/Scenes/EditorSceneSession.cs:488-501`, `:509-516`, `:537-572`). Tile painting requires Tile Paint mode, an open Tilemap tool, and the paint toggle on (`Editor.Backend/Maps/MapToolService.cs:41-54`, `:201-203`, `:235-241`; `Editor.Backend/Maps/PaintModeCoordinator.cs:9-13`, `:51-84`); editing commands are rejected while playing (`Editor.Backend/Commands/CommandDispatcher.cs:56-62`). An automated render smoke now runs in `npm.cmd run build`, SSR-rendering `EditorShell` to assert the toolbar, mode labels, simulation labels, and initial disabled states (`Engine.Frontend/frontend/tools/render-smoke.mjs:12-63`, `Engine.Frontend/frontend/package.json:9-11`). The C# frontend suite is source-contract only. The author supplied GUI/saved-project visual coverage; A12 still requires the content round trip, the viewport-click z-order and Preferences Save placement fixes, EyeDropper/WebView, AX1–AX4, and the end-to-end run.

### 4.2 Authoritative WinForms parity list

These tools/capabilities are what count as WinForms parity for Alpha v1. They come from the author's description of the current WinForms editor, not from older TODO prose.

1. **Database viewer/editor** — spreadsheet-like view for creating and editing databases; databases store `DataComponent` rows; mass editing in one place; add item/row with generated ID; save through current serialization.
2. **Tilemap editor** — tile picker backed by PNG tilesheet sliced by tile size/scale; requires a database of tile `DataComponent`s; tile IDs/values are stored in the tilemap; painting happens directly in the scene viewport; renderer uses stored values.
3. **Project folder browser** — view project folder; add folders/items that the dev-branch content pipeline picks up and turns into XNB files.
4. **Scene hierarchy view** — add GameObjects, drag/drop, parent/reparent, show active scene structure.
5. **Scene viewport** — live editable scene instance; `UsedInEditor` gating; play/pause/stop that activates all systems, serializes before play, and reloads on stop; gizmos; transform-backed move/scale tools; mandatory non-removable `TransformComponent`; editor camera separate from game camera.
6. **Inspector panel** — Unity-style cards per GameObject/component, exposed properties editable, `GameEvent` wiring semantics preserved.
7. **Engine console/log viewer** — log replay and live log display.
8. **FPS counter** — the only debug-style readout present in WinForms today.

**Landed parity evidence (not yet an A12 acceptance claim):** Database (`Editor.Backend/Databases/DatabaseCommands.cs:44-110`), Tilemap (`Editor.Backend/Maps/MapCommands.cs:41-127`), Assets/file commands (`Editor.Backend/Files/ProjectFileCommands.cs:62-169`), Hierarchy (`Editor.Backend/Scenes/EntityCommands.cs:31-130`), Scene viewport state/play controls (`Editor.Backend/Scenes/SimulationCommands.cs:19-44`, `Engine.Frontend/Shell/SimulationStateBridge.cs:23-56`), Inspector (`Editor.Backend/Properties/PropertySchemaService.cs:328-347`, `Editor.Backend/Scenes/ComponentCommands.cs:11-97`), Console (`Editor.Backend/Logging/LogCommands.cs:18-28`), FPS (`Engine.Frontend/frontend/src/components/FpsCounter.jsx`) — each have a live UIA smoke log under `.superpowers/sdd/phase5-6-alpha-completion/`; the 2026-11-28 core-tool pass adds logs under `.superpowers/sdd/2026-11-28-react-core-tools-alpha/`. Caveats carried into A12: the native viewport now renders the live scene through `GameHost` when a frame resolves (`Editor.Backend/Scenes/EditorSceneSession.cs:589-627`, `Engine.Frontend/Viewport/FrontendGame.cs:113-190`, `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`) but selection overlays and draggable gizmos are landed; the author reports them appearing and working, though no pixel-level acceptance artifact is recorded, `ViewportSimulationState.ShouldRunSystem` is a staged gate with no frontend ECS system host, WinForms has no active FPS counter class (the readout is an Alpha addition), `map.save` is not exposed, HTML5 drag/drop and JavaScript `prompt`/`confirm` mutations were not UIA-drivable, and file preview remains metadata-only. Input mapping and the assets browser are Alpha closeout items, not parity entries. Camera panning is frontend-only (right-drag + WASD/Arrows); play mode disables pan. No zoom; transform tools are landed. The Preferences native tool window is source-contract covered (`Engine.Frontend.Tests/PreferencesBundleTests.cs`), not UIA-smoked.

### 4.3 Alpha-specific host/tool requirements

These are not WinForms parity items, but they are needed to finish the React host or close Alpha v1:

- landed: backend property-schema service and command metadata for metadata-driven tools (`Editor.Backend/Properties/`);
- landed: declarative view/tool framework closeout, eleven built-in manifests, practical default geometry, and stale `project` id pruning (`Engine.Frontend/tools/builtins/`, `Editor.Backend/Tools/BuiltInToolIds.cs:7-25`, `Engine.Frontend/frontend/src/components/ToolHost.jsx:3-20`, `Editor.Backend/Settings/UserSettingsService.cs:163-216`);
- landed: play/pause/stop commands, React controls, native event bridge, and a live UIA smoke; live engine-scene viewport rendering through a lazily resolved backend frame (`Editor.Backend/Viewport/EditorViewportFrameSource.cs:11-30`, `Engine.Frontend/Viewport/FrontendGame.cs:113-190`) and automatic backend content build on successful project open (`Editor.Backend/Content/EditorContentBuildService.cs:50-127`, `Engine.Frontend/Host/EditorBackendHost.cs:223-248`, `:251-298`); native selection overlays/draggable gizmos are landed, while public build-job commands and live ECS system gating still open;
- landed: input action mapping as DTO-only editor metadata with inline row-scoped binding cells (`Editor.Backend/Input/InputActionCommands.cs:30-89`, `Engine.Frontend/frontend/src/components/InputActionsTool.jsx:45-80`);
- landed: assets browser over approved `files.*` + `scene.activate` commands with an Explorer tree, breadcrumbs, templates, OS open/reveal, and metadata-only preview (`Editor.Backend/Files/ProjectFileCommands.cs:62-169`, `Engine.Frontend/frontend/src/components/AssetsBrowserTool.jsx:45-129`, `:432-451`);
- **open (A12):** content-pipeline validation against the author's dev-branch workflow on the saved `AnotherUITest`/`Fonts`/`UITest` projects — the automatic host trigger is landed (`Engine.Frontend/Host/EditorBackendHost.cs:244-245`, `:251-298`); the author verified a real round trip first hand (added a `fonts` asset → XNB built → played via `AudioComponent`, 2026-12-01).
- ~~**open (A12):**~~ final end-to-end acceptance run for A1/A2/A5/A8 — **author-verified first hand (open → edit → save → close → reopen → play, multiple times, 2026-12-01); A12 accepted 2026-12-01.** WinForms/DesktopGL GUI checks: the author supplied visual coverage and first-hand verification. The deferred DesktopGL half landed 2026-12-02 as A39: a generated `Source/<Name>.Desktop` host (over `Engine.Desktop.Host`) launched a copy of `Fonts` outside the editor with its manifest scene, database/map, content root, UI font, and custom script types loaded; author pixel acceptance remains with the B0 GUI smoke.
- ~~**open (AX1/A14):**~~ audio, animation, prefabs, and runtime camera engine subsystems plus usable React tools/runtime paths — **landed 2026-11-30/12-01, author-verified first hand.**
- ~~**open (AX2/A15):**~~ viewport aspect ratio and project-resolution behavior — **landed 2026-12-01, editor-side letterbox author-verified.**
- ~~**open (AX3/A16):**~~ standalone sprite slicer tool/manifest and commands — **landed 2026-11-30/12-01, author-verified.**
- ~~**open (AX4/A17):**~~ measured performance work and the ECS query planner — **landed 2026-12-01 behind a measured baseline; public query API untouched.**
- ~~**open (A18):**~~ viewport-click z-order and Preferences Save placement regressions — **fixed and author-verified 2026-11-30/12-01; A18 accepted.**
- ~~**open (A19):**~~ Assets import path, drag-and-drop import, watcher/content-build signal — **landed 2026-12-01; add/build/hot-reload round trip author-verified.**
- ~~**open (A20):**~~ gameplay input — **accepted 2026-11-30 on automated evidence.**

### 4.4 Explicitly not in Alpha v1

- CSV database round-trip; it does not exist.
- Mod folder convention, unless required by the React tool framework.
- Debug overlays other than FPS and the log console.
- Non-DesktopGL platform cleanup.
- WinForms feature work, `MockGame` behavior changes, `.mgcb` repair, 3D, networking, Lua, Vulkan/other backends, and localization-as-a-new-feature.

## 5. Beta v1 target

Beta starts only after Alpha v1 acceptance. The decomposed B-series task list lives in [15-beta-todo.md](15-beta-todo.md) (created 2026-12-02 with the author's design decisions — node-graph framework as the keystone for dialogue/animation-tree/noise/shader tools, inspector display attributes, timeline tool, curve editor; see that document for per-task scope and the decision log). Major features:

- Pathfinding helpers and a pathfinding visualizer.
- Random-number and noise generators with preview tooling — upgraded by the B3.1 node-based noise graph (FBM parameters as first-class node properties, 2D/3D sampling, z-slice + fog previews).
- Save-game state: global variables owned by `GameManager`, serialized alongside modified scenes. Prerequisite for the B2.2 dialogue variables.
- Graphics-backend abstraction; DesktopGL remains the shipped backend until this is working.
- Full UI rework and polished UI editor.
- Tier-3 authored backend commands for third-party dockable tools, using the reserved [tool framework ABI](superpowers/specs/2026-11-25-react-editor-tool-framework-design.md).
- Particle system and authoring (emitters, bursts, additive blends) moved out of Alpha AX1; particles plus piano-roll/chiptune authoring, a 5-band synth, and fuller animation tools land here.
- Pixel art editor, palette swap/recolor tool, sprite atlas packer, bitmap font generator, sound effect editor, and curve/tween editor — the curve/tween editor is formalized as B1.3 (`.curve` assets, one curve per file).
- Dialogue/quest tree editor backed by database strings — formalized as B2.2 on the B2.1 node-graph framework.
- 2D lighting runtime in two tiers — a basic falloff-map pass and a normal-map-aware pass — formalized as B5 (the Full Release "2D lighting editor" remains the authoring UI on top of it).
- Localization workflow tool: side-by-side languages, pseudo-localization, CSV export.
- YAML diff/merge helper and hot reload manager panel.
- Non-DesktopGL platform work after Alpha, only when the target is explicitly started.

## 6. Full Release v1 target

Full Release v1 is the first general-purpose release target. Major features:

- Networking.
- UI layout editor.
- Visual scripting / node graph — the natural successor to the abandoned Lua idea.
- State machine / behaviour tree editor.
- Build and deploy profiles.
- Audio mixer / bus routing.
- Shader / 2D effect editor.
- 2D lighting editor (authoring UI — light placement/painting, occlusion/shadows — on the Beta B5 runtime).
- Replay / recording tool for bug reports.
- Custom content processor authoring.
- Packaged tool distribution / extension manager for the tier framework.
- Packaged mod distribution.

## 7. Beyond v1 and explicitly not targets

These are ideas, not scheduled features:

- 3D toolchain and 3D tooling.
- Multi-user collaborative editing.
- AI-assisted sprite/tile generation.
- Procedural level generation.
- Cloud asset sync / publishing.
- Cutscene / timeline editor.
- Advanced skeletal 2D animation.
- Lua scripting.
- A separate localization system — databases already cover it (§3.1).

## 8. Relationship to the archived health pass

[11-health-todo.md](11-health-todo.md) is an archive index for the closed hardening pass; the full historical checklist is at [archive/11-health-todo.md](archive/11-health-todo.md). The remaining health items were carried forward as follows:

- **P2-6 (commands/dirty)** is part of the new console host foundation.
- **P2-7 (inspector metadata)** becomes a backend property-schema service, not a port of the WinForms `PropertyGrid` internals.
- **P3-4 (WinForms dirty tracking)** was dropped as a standalone item because WinForms is deprecated.
- **P3-5 (platform stubs)** is post-Alpha cleanup, not an Alpha acceptance item.
- **P3-6 (content drift)** is Alpha content validation against the author's dev-branch pipeline, not blind repair of stale checked-in config.
- **P1-10's deferred collision-callback signature** is a runtime decision recorded in [13-refactor-todo.md](13-refactor-todo.md).
- **P3-3** landed as an engine host policy: assembly swaps report `ReloadRequired`, and `scene.reload` reloads the primary active scene from disk (`Engine/Runtime/GameHost.cs:249-288`). Frozen WinForms is not wired to that event, and scenes attached without a file path cannot be reloaded.

## See also

- [00-status-and-scope.md](00-status-and-scope.md) — what exists today
- [14-alpha-todo.md](14-alpha-todo.md) — active task queue for the current target
- [10-known-issues.md](10-known-issues.md) — catalogue this roadmap works through
- [11-health-todo.md](11-health-todo.md) — archived hardening pass
- [08-react-editor-boundary.md](08-react-editor-boundary.md) — proposed React editor API surface
- [2026-11-25-react-editor-tool-framework-design.md](superpowers/specs/2026-11-25-react-editor-tool-framework-design.md) — approved tool framework design
- [04-databases.md](04-databases.md) — the localization/data-authoring backbone
- [13-refactor-todo.md](13-refactor-todo.md) — refactor inventory; AX4 performance subset promoted to A17
