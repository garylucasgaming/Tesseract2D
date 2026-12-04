# 08 — React Editor Boundary

This document describes what a non-WinForms editor needs from the engine. The public engine-facing API for build jobs is still design, but a host-side automatic content-build trigger is landed (`Engine.Frontend/Host/EditorBackendHost.cs:223-248`, `:251-298`); the host-side typed command/event bridge, project/settings services, tool registry, launcher-as-editor shell, backend-owned scene/session, live viewport frame source, metadata-driven property schema, and all eleven built-in React tools now exist in `Engine.Frontend/` and `Editor.Backend/`. The WinForms UI still mutates live `Engine.Core` objects in-process. The chosen replacement is a **.NET console application hosting a Photino webview for React and a native MonoGame `Game` viewport**.

**Status:** `Working` for the typed command/event bridge, eleven built-in tool manifests/React bodies, the DTO-only component/property/entity/database/map/file/input command services, editor-only icon and sibling-order settings commands, bounded tool-panel scrolling, landed Inspector `GameEvent` editing, host-side automatic content build after a successful project open (`Editor.Backend/Content/EditorContentBuildService.cs:15-18`, `:50-61`, `:94-127`; `Engine.Frontend/Host/EditorBackendHost.cs:223-248`, `:251-298`), the live engine-scene render path (`Editor.Backend/Viewport/EditorViewportFrameSource.cs:11-30`, `Engine.Frontend/Viewport/FrontendGame.cs:113-190`), and the 2026-11-30 QoL paths (`Working` for source/generated contracts and author-reported GUI: non-persistent theme preview, owner-bound tool windows, custom color picker, single-header tools, severity-colored Console text, Assets reveal, and paint-mode orchestration); `Partial` for scene/selection navigation, play/pause/stop with a staged `UsedInEditor` gate, file metadata-only preview, native tool-window presentation (`Editor.Backend/Scenes/EditorSceneSession.cs:12-16`, `Editor.Backend/Input/InputActionCommands.cs:30-89`, `Engine.Frontend/frontend/src/components/ToolHost.jsx:13-22`), `window.EyeDropper` availability, the viewport-click z-order and Preferences Save placement regressions, and pixel-level acceptance; `Stub` for public script/content build-job commands; `Working` for the persistent `Viewport Tools bar` and native selection overlays/draggable gizmos; `Experimental` for the shell/viewport foundation (`Engine.Frontend/README.md:1-10`). The native viewport renders the active engine scene when a backend frame resolves and draws themed placeholders only when no frame is available or a live draw fails (`Engine.Frontend/Viewport/FrontendGame.cs:259-285`, `:287-318`). See [12-future-roadmap.md §4](12-future-roadmap.md) for scope and [14-alpha-todo.md](14-alpha-todo.md) for landed evidence.

## 1. Why a browser cannot simply replace the WinForms UI

The current editor is not a thin client:

- It hosts a MonoGame viewport through `MonoGame.Forms.DX` (`Editor/MGWindowControl.cs:19`).
- It compiles gameplay C# with `dotnet build` (`Editor/Utilities/ScriptCompiler.cs:21-77`).
- It loads the gameplay assembly once into a collectible `AssemblyLoadContext` and marks it as the resolver's preferred copy (`Editor/Utilities/ScriptAssenblyManager.cs:23-48`, `Engine/Utilities/TypeResolver.cs:148-155`).
- It builds MonoGame content (`Editor/Form1.cs:388-420`).
- It reads/writes the local filesystem (projects, scenes, databases, assets).
- It reflects over live engine objects for the inspector (`Editor/FilteredPropertyWrapper.cs`, `Editor/PropertyWrappers/*`).

All of that requires a **local backend process** with filesystem and .NET runtime access. A React frontend can own panels, trees, forms, and a WebGL viewport — but it needs a service that owns the engine session.

```mermaid
flowchart LR
    subgraph React["React frontend (Photino webview)"]
        UI["Panels: Assets, Hierarchy, Inspector, Databases, Maps, Tools, Console"]
    end

    subgraph Host[".NET console host (foundation only)"]
        Bridge["Photino JS↔.NET message bridge<br/>slot geometry + typed commands/events"]
        Session["EditorSceneSession: one DTO-backed active scene<br/>not the full live engine session"]
        Meta["Property metadata service<br/>schema + typed read/write commands; GameEvent choices landed; general reference-choice discovery still open"]
        Build["Script jobs / public content.build<br/>not implemented; host auto-build on open"]
        Viewport["Native MonoGame Game viewport<br/>live GameHost frame + placeholder fallback"]
    end

    subgraph Engine["Engine.Core + Engine.Content"]
        Core["ECS, serializers, databases, physics"]
        Content["Content builder"]
    end

    UI <-->|"Photino messages"| Bridge
    Bridge --> Session
    Bridge --> Meta
    Bridge --> Build
    Bridge --> Viewport
    Session --> Core
    Build --> Content
    Viewport --> Core
```

The existing `Engine.Web` and `Engine.Multiplatform.Blazor.GL` projects are **game runtime hosts** (KNI + Blazor WebAssembly), not editor backends. The transport is Photino's message bridge inside the new console host, not HTTP. It carries both the viewport-slot rectangle from React in webview-client coordinates (`Engine.Frontend/frontend/src/components/EditorShell.jsx:95-131`, especially `:100-113`) and typed command/event envelopes (`Engine.Frontend/Bridge/BackendBridge.cs:36`, `Engine.Frontend/frontend/src/bridge.js:65`). Identical log events use a continuous quiet-gap dedupe at native delivery: a repeat inside the one-second window is suppressed and refreshes its timestamp, keyed by severity/source/category/message and bounded to 256 cached keys; buffered `log.replay` entries are unaffected (`Engine.Frontend/Bridge/BackendBridge.cs:14-22`, `:127-177`, `Engine.Frontend.Tests/BackendBridgeTests.cs:244-281`). The host converts slot offsets through the launcher/editor window's Win32 client origin (`Engine.Frontend/Shell/EditorShellController.cs:70-99`, `Engine.Frontend/Shell/ViewportPlacement.cs:16-23`). The backend registers 75 catalog commands plus `command.describe` (76 ids), covering scene/hierarchy/entity, prefab, audio-preview, spritesheet, component, property, database, map, project/settings/files, simulation, input, tools, log, editor-only icon/order operations, and non-persistent theme preview (`Editor.Backend/Scenes/ComponentCommands.cs:11-97`, `Editor.Backend/Scenes/EntityCommands.cs:31-130`, `Editor.Backend/Scenes/PrefabCommands.cs:32-79`, `Editor.Backend/Audio/AudioCommands.cs:34-57`, `Editor.Backend/Spritesheets/SpritesheetCommands.cs:27-86`, `Editor.Backend/Scenes/SceneCommands.cs:24-70`, `Editor.Backend/Properties/PropertyCommands.cs:25-98`, `Editor.Backend/Databases/DatabaseCommands.cs:44-110`, `Editor.Backend/Maps/MapCommands.cs:41-127`, `Editor.Backend/Files/ProjectFileCommands.cs:62-169`, `Editor.Backend/Input/InputActionCommands.cs:30-89`, `Editor.Backend/Settings/EntityIconCommands.cs:26-115`, `Editor.Backend/Settings/SettingsCommands.cs:59-99`, `Engine.Frontend/Host/EditorBackendHost.cs:85-124`, `:130-133`; verified by `Engine.Frontend.Tests/EditorBackendHostTests.cs:100-101`, `:115-116`, `Editor.Backend/Settings/HierarchyOrderCommands.cs:25-61`). Every tool open assigns a fresh generation, replaces any existing native window, and rejects older generations (`Editor.Backend/Tools/ToolSession.cs:89-121`, `Engine.Frontend/Shell/ToolWindowManager.cs:100-119`). Native closes dispatch generation-scoped `tools.close` (`Engine.Frontend/Host/NativeToolClosePublisher.cs:7-41`), so a late close cannot remove a reopened tool (`Editor.Backend/Tools/ToolCommands.cs:55-73`); command handlers suppress no-op events and the editor shell refreshes its tool list on `ToolClosed` with a request token that discards stale `tools.list` responses (`Engine.Frontend/frontend/src/components/EditorShell.jsx:14-15`, `:22-27`, `:45-56`; `Engine.Frontend.Tests/EditorShellCloseRaceTests.cs:11-37`). Secondary tool windows are created on the Photino message-loop thread; the closing handler captures geometry on that thread before signalling the waiter, and the manager reports the captured value without reading native properties off-thread (`Engine.Frontend/Shell/PhotinoToolWindowFactory.cs:22-86`, `:126-186`; `Engine.Frontend/Shell/ToolWindowManager.cs:264-284`, `:331-355`). This fixed the live stale-chip race; no native property read now blocks the close waiter.

### Theme preferences (`Working` for generated tokens)

Preferences is now a native Photino tool window (not a shell DOM modal); it does not compete with the native viewport's HWND for z-index. `UserSettingsDto.ThemeColors` is normalized at the settings boundary (`Editor.Backend/Settings/ThemeTokenCatalog.cs:9`, `:42`, `Editor.Backend/Settings/UserSettingsDto.cs:11`, `Editor.Backend/Settings/UserSettingsService.cs:221`), and `FrontendThemeState` publishes an immutable overlay of valid overrides on generated `EditorTheme` defaults (`Engine.Frontend/theme/FrontendThemeState.cs:32`, `:57`, `:101-139`). `Program` loads settings once, reloads persisted settings on `SettingsChanged`, applies `ThemePreviewChanged` payloads through `ApplyPreview` without a disk load/save, and passes the resulting snapshot to the viewport (`Editor.Backend/Events/EditorEventTypes.cs:20`, `Engine.Frontend/Program.cs:34-46`, `Engine.Frontend/theme/FrontendThemeState.cs:72-89`); `FrontendGame` and `FrontendViewportRenderer` keep the existing update/render order and `finally { End(); }` behavior while reading canvas, grid, and axis colors from the snapshot (`Engine.Frontend/Viewport/FrontendGame.cs:289`, `:342-343`, `:357-358`; `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:52-90`, `:109-110`). The manifest declares both preview commands and the preview event (`Engine.Frontend/tools/builtins/preferences/tool.json:8-9`). Preferences is created through the existing `tools.open` / `ToolHost` pathway (`Engine.Frontend/frontend/src/components/EditorShell.jsx:133-141`, `:233-241`; `Engine.Frontend/frontend/src/components/ToolHost.jsx:13-22`, `:89-104`; `Engine.Frontend/frontend/src/components/PreferencesTool.jsx:25-34`); it applies saved overrides on startup and on `SettingsChanged` even when closed (`Engine.Frontend/frontend/src/components/EditorShell.jsx:53-61`, `:70-75`). The 2026-11-30 pass adds guarded React consumption of `ThemePreviewChanged` (`EditorShell.jsx:70-75`) and a custom `ColorPicker` with saturation/value field, hue slider, hex input, and optional EyeDropper (`Engine.Frontend/frontend/src/components/ColorPicker.jsx:12-26`, `:28-69`, `:79`, `:98-145`; pure helpers at `Engine.Frontend/frontend/src/color.js:7-14`, `:16-67`). Drafts apply locally, send debounced `theme.preview.set` calls, and clear on close unless saved; only `settings.save` persists a fresh full settings DTO (`Engine.Frontend/frontend/src/components/PreferencesTool.jsx:46-55`, `:85-95`, `:113-131`). The Save toolbar is pinned above the scrolling token grid (`Engine.Frontend/frontend/src/styles.css:3279-3294`), and the EyeDropper is explicitly disabled with a fallback title when `window.EyeDropper` is absent (`ColorPicker.jsx:59-69`, `:136-145`). The Node color contract is `npm run test:color` (`Engine.Frontend/frontend/package.json:9`). Generated `theme.css`/`EditorTheme.cs` remain build outputs; overrides are user settings only. See the [approved design](superpowers/specs/2026-11-29-frontend-theme-preferences-design.md) for scope limits: roughly 125 stylesheet literals and hardcoded glow tokens are not yet parameterized, and [10-known-issues.md](10-known-issues.md) for the WebView-dependent EyeDropper limitation.

### Shell resize behavior (`Working` for this narrow path)

The Photino editor shell now has a single `300x220` native floor: `ShellOptions.EditorMinSize` (`Engine.Frontend/Shell/ShellOptions.cs:25`) is consumed by `LauncherWindow.ActivateEditor` on the Photino UI thread (`Engine.Frontend/Shell/LauncherWindow.cs:111`). Console text wraps instead of forcing horizontal overflow (`Engine.Frontend/frontend/src/styles.css:1197-1205`, `:1715-1718`), and the compact breakpoint below 560px wide or 420px tall hides header, tool chips, status footer, and viewport placeholder while collapsing shell rows (`Engine.Frontend/frontend/src/styles.css:2200-2210`). The shipped inlined bundle is checked by selector-scoped contract tests (`Engine.Frontend/wwwroot/index.html:17`, `Engine.Frontend.Tests/ResizeCssTests.cs:10-72`). Because every window is chromeless, the same breakpoint surfaces a floating `.window-compact-chrome` cluster so minimize/maximize/close stay reachable after the header is hidden (`Engine.Frontend/frontend/src/styles.css:4484-4511`).

A controller live smoke with UIA plus `GetWindowRect`/`MoveWindow` verified the rendered result: native editor bounds of exactly 900x600 and 300x220, a 150-character `Missing.scene` error replayed into the Console tool (`Editor.Backend/Scenes/EditorSceneSession.cs:132-145`, `Engine.Frontend/frontend/src/components/ConsoleTool.jsx:47-59`), native Console bounds of 300x220 with all 14 UIA text elements inside `window right + 2px` (0 violations in the live smoke), and header/tool/status hidden at 300x220 then visible again at 1280x800. Project-resolution letterboxing landed with A15 (`Engine/Runtime/ViewportLayout.cs:21-39`; `FrontendGame.ComputeGameViewport`), and A38 made the owned viewport window track the shell below the target resolution: the last slot placement is clamped to the shell client rectangle and re-asserted whenever the native client drifts (`Engine.Frontend/Shell/ViewportPlacement.cs` `ClampTo`, `Engine.Frontend/Viewport/FrontendGame.cs` `EnsureViewportGeometry`). Evidence: [R3 resize report](../.superpowers/sdd/phase5-6-chat/task-R3-resize-report.md), [14-alpha-todo.md](14-alpha-todo.md) A38.

### Tool UX boundary (`Working` for direct-edit paths)

The 2026-11-28 Track 1 UX changes stay behind the existing DTO commands and do not add a bridge command or engine coupling: hierarchy inline rename/root drop uses `entity.rename`/`entity.reparent`, inspector per-card removal and draft fields use `component.remove`/`property.set`/`entity.rename`, database inline cells use `database.row.set`, and the Assets tree uses the same `files.*` services with authored inline SVG icons (`Engine.Frontend/frontend/src/components/HierarchyTool.jsx:142`, `:333`, `:353`, `:406`; `InspectorTool.jsx:49-59`, `:343`, `:536-540`; `DatabaseTool.jsx:27-103`, `:312-356`; `AssetsBrowserTool.jsx:45-73`, `:317-360`; `Engine.Frontend.Tests/HierarchyEditBundleTests.cs:194-235`, `InspectorBundleTests.cs:179-218`, `DatabaseToolBundleTests.cs:142-202`, `:370-395`, `AssetsBrowserBundleTests.cs:176-206`). Source-contract regressions cover these paths because no JS DOM test runner exists; HTML5 drag/drop is not UIA-drivable.

The 2026-11-28 Track 2 tilemap pass stays behind the same DTO boundary. `map.tile.size` only sets size/scale; `map.tile.type.set` binds a spritesheet index to a database row; `map.tile.custom-value.set` writes `TileProperties[tileIndex]`; `map.tile.value.set` still writes a grid cell; non-mutating `map.tile.select` loads a stored row/value for the picker; and non-mutating `map.paint.mode.set` emits `MapPaintModeChanged` with `TilePickerDto.paintMode` (`Editor.Backend/Maps/MapCommands.cs:41-127`, `Editor.Backend/Maps/MapToolDto.cs:39-58`, `Editor.Backend/Events/EditorEventTypes.cs:10`). The React picker reads that DTO field, labels coordinates as `Grid Column`/`Grid Row`, and overlays the selected tile's custom value (`Engine.Frontend/frontend/src/components/TilemapTool.jsx:23-58`, `:136-138`, `:183-184`, `:268-279`). The native paint controller starts disabled, gates `TryPaint` on `SetPaintMode`, and its router follows `MapPaintModeChanged` or a boolean `paintMode` on `MapTileChanged`, ignoring malformed payloads without throwing (`Engine.Frontend/Viewport/ViewportTilePaintController.cs:40-58`, `Engine.Frontend/Viewport/ViewportTilePaintRouter.cs:42-84`). No `Engine.Core` type, `Map`, `Grid`, or `DataComponent` crosses the DTO command path; the viewport now renders a live engine scene when a frame resolves (`Editor.Backend/Viewport/EditorViewportFrameSource.cs:25-29`, `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`), with themed placeholders reserved for the no-frame/failed-frame fallback (`Engine.Frontend/Viewport/FrontendGame.cs:259-285`, `:287-318`).

The 2026-11-28 Track 3 entity-icon pass also stays behind the DTO boundary. `UserSettingsDto.EntityIconsByScene` stores editor-only shape/color/file-name assignments by normalized scene path and entity id (`Editor.Backend/Settings/UserSettingsDto.cs:24-29`, `Editor.Backend/Settings/UserSettingsService.cs:174`, `:272`). `EntityIconService` is the single filesystem boundary: custom images are top-level files in `<projectRoot>/Editor/Icons`, limited to `.png`/`.jpg`/`.jpeg`/`.gif`/`.webp`, 256 KiB, non-reparse files, and magic-byte-verified MIME types before a data URL is returned; a stale stored file reports `imageIssue` without changing settings (`Editor.Backend/Settings/EntityIconService.cs:10`, `:138-215`, `Editor.Backend/Settings/EntityIconDto.cs:46-53`, `:116-143`). `entity.icon.get` is read-only and returns `{ scenePath, icons, images }` for the active scene; `entity.icon.set` requires an existing entity, writes settings only, emits `SettingsChanged`, and declares `Undoable=false`/`MutatesScene=false` (`Editor.Backend/Settings/EntityIconCommands.cs:26-115`). Both commands canonicalize GUID entity ids while preserving non-GUID keys. Both ids, `SettingsChanged`, and the required settings permissions are declared in the Hierarchy manifest and README (`Engine.Frontend/tools/builtins/hierarchy/tool.json:7-9`, `Engine.Frontend/tools/builtins/hierarchy/README.md:14-38`). React loads the scene-wide map with a stale-response token, renders authored inline SVG or validated image data URLs, and writes through `entity.icon.set` (`Engine.Frontend/frontend/src/components/HierarchyTool.jsx:9-17`, `:198`, `:253-261`, `:369-381`, `:641-737`; `Engine.Frontend/frontend/src/styles.css:386-522`). No engine DTO, scene DTO, manifest schema, or live engine-scene rendering was added; icon behavior is guarded by C# source-contract tests because no JS DOM runner exists.

The approved [2026-11-28 tool-UX follow-up design](superpowers/specs/2026-11-28-react-tool-ux-followups-design.md) stays behind the same boundary. Tile selection is a non-mutating picker read: clicking a tilesheet cell dispatches `map.tile.select` and the picker initializes its selected index/row/paint-mode/value from the returned `TilePickerDto` (`Editor.Backend/Maps/MapCommands.cs:57-67`, `Editor.Backend/Maps/MapToolDto.cs:39-58`, `Engine.Frontend/frontend/src/components/TilemapTool.jsx:23-58`, `:136-138`, `:277`). Panel sizing is CSS-only: `.tool-content > .panel` is bounded with `min-height: 0` and four inner scroll regions get a 4px bottom inset, with no native minimum-size or density redesign (`Engine.Frontend/frontend/src/styles.css:1702-1709`, `:1958-1972`, `:2350-2360`, `:2510-2523`, `:3072-3081`). Sibling order is editor-only user settings (`UserSettingsDto.HierarchyOrderByScene`), normalized with canonical entity keys and applied to the existing flat hierarchy DTO without adding a field (`Editor.Backend/Settings/UserSettingsDto.cs:35-36`, `UserSettingsService.cs:175`, `:310-338`, `Editor.Backend/Settings/EntityIconDto.cs:84-92`, `Editor.Backend/Scenes/EditorSceneSession.cs:195-230`). `entity.reorder` writes those settings, declares `MutatesScene=false`/`Undoable=false`, and emits `SceneHierarchyChanged`; React ignores that command's own event and draws a before/after insertion line only for valid sibling drops while button drops still reparent (`Editor.Backend/Settings/HierarchyOrderCommands.cs:25-61`, `Engine.Frontend/frontend/src/components/HierarchyTool.jsx:30`, `:356-368`, `:499-563`, `:570-586`, `Engine.Frontend/frontend/src/styles.css:583-645`). No engine file, scene/entity DTO field, or manifest schema changed; drag/drop and DOM behavior remain source-contract evidence.

### Tool window minimum sizes (`Working`)

Built-in manifests may declare positive `minWidth`/`minHeight`; `ToolManifestLoader` validates them and rejects zero/negative values (`Editor.Backend/Tools/ToolManifestLoader.cs:91-92`, `:225-233`). `ToolSession` clamps saved/default geometry through `WindowGeometryDto.WithMinimumSize` and forwards the floor on each `ToolWindowDto` (`Editor.Backend/Tools/ToolSession.cs:144`, `:245-248`, `:266-267`; `Editor.Backend/Settings/WindowGeometryDto.cs:14-22`; `Editor.Backend/Tools/ToolWindowDto.cs:26-28`). `PhotinoToolWindowFactory` applies both axes to `nativeWindow.MinSize` when present (`Engine.Frontend/Shell/PhotinoToolWindowFactory.cs:91-93`). The Database bundle uses a `900x520` default and `720x420` floor (`Engine.Frontend/tools/builtins/database/tool.json:20-22`), guarded by loader/session/source-contract tests (`Editor.Backend.Tests/ToolManifestLoaderTests.cs:76`, `:102`; `Editor.Backend.Tests/ToolSessionGeometryTests.cs:146`; `Engine.Frontend.Tests/ToolWindowMinimumSizeSourceTests.cs:13`, `:26`; `Engine.Frontend.Tests/BuiltInToolManifestTests.cs:69`). This is a native window floor only; the editor shell keeps its separate `300x220` floor, and real docking remains absent.

Tool-window writes merge into a freshly loaded settings DTO on every save (`Editor.Backend/Tools/ToolSession.cs:273-290`): geometry/visibility/open-id changes re-read the settings file, copy only the tool fields onto it, save, and refresh the session cache. Without this, the session's startup snapshot overwrote everything other writers (Preferences `settings.save`, entity icons, hierarchy order) had persisted since startup — the reported "preferences do not survive an editor restart" defect. Regression: `Editor.Backend.Tests/ToolSessionGeometryTests.cs` `ToolWindowWritesPreservePreferencesSavedBetweenSessionWrites`.

### Viewport tools bar, gizmos, and simulation baseline (Working)

- The persistent `Viewport Tools bar` mirrors the backend's single authoritative mode: four React buttons emit `viewport.mode.set`, and `ViewportModeChanged` updates both React and the native viewport state (`Engine.Frontend/frontend/src/components/EditorShell.jsx:14-32`, `:266-300`; `Engine.Frontend/Shell/ViewportToolModeBridge.cs:21-26`, `:38-53`; `Editor.Backend/Viewport/ViewportToolModeService.cs:15-23`).
- An automated render smoke now executes inside `npm.cmd run build` (`Engine.Frontend/frontend/package.json:9-10`), using Vite's JS API and `react-dom/server` to render `EditorShell` in Node without jsdom. It checks `aria-label="Viewport tools"`, all four mode labels, the Play/Pause/Stop labels, and the initial Editor-mode states derived by `simulationAvailability(simulationMode)` (`Engine.Frontend/frontend/tools/render-smoke.mjs:12-63`; `Engine.Frontend/frontend/src/components/EditorShell.jsx:44`, `:247-259`). The C# frontend suite is source-contract only (source text and shipped bundle, not component mount), so this render smoke is the executable guard against undefined-render-scope defects. Saved-project, GUI, content, pixel, and batch acceptance stays manual.
- Native `selection overlays and draggable gizmos` are wired without sending engine objects over the bridge: the frame snapshot carries `SelectedId`/`GizmoMode`, the renderer draws handles from `TransformComponent`, and `Program` dispatches final absolute transform values through the command catalog (`Editor.Backend/Viewport/EditorViewportFrame.cs:11-18`, `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:141-168`, `Engine.Frontend/Viewport/ViewportGizmoController.cs:135-172`, `Engine.Frontend/Program.cs:63-100`, `Editor.Backend/Scenes/TransformCommands.cs:14-18`).
- Play saves the canonical scene and Stop reloads it: `Play()` writes the active `.scene` and sibling maps at their project-relative path, marks the scene clean, and stores that path as the baseline; `Stop()` reloads the same path and clears the baseline (`Editor.Backend/Scenes/EditorSceneSession.cs:488-501`, `:509-516`, `:537-572`).
- Tile painting requires Tile Paint mode, an open Tilemap tool, and the paint toggle on. `MapToolService.EffectivePaintMode` combines the requested toggle with those gates, `Paint`/`SetValue` call `RequireEffectivePaintMode`, and `PaintModeCoordinator` clears stale requests on `ViewportModeChanged`, `ToolClosed`, or `SimulationStateChanged` (`Editor.Backend/Maps/MapToolService.cs:41-54`, `:201-203`, `:235-241`; `Editor.Backend/Maps/PaintModeCoordinator.cs:9-13`, `:51-84`).
- Mutating and editor-only commands are blocked while playing, including `viewport.mode.set` and `map.paint.mode.set`, while simulation/read commands remain available (`Editor.Backend/Commands/CommandDispatcher.cs:56-62`). A12 still requires manual saved-project, GUI, content-pipeline, and pixel-level checks; the landed source path is not acceptance.

### 2026-11-30 editor QoL parity pass (`Working` for source/generated contracts; `Partial` for manual GUI)

- Tool windows are owner-bound through an optional provider on `ToolWindowManager`/`PhotinoToolWindowFactory` (`Engine.Frontend/Shell/ToolWindowManager.cs:34`, `:44`; `Engine.Frontend/Program.cs:169-170`), applied on `WindowCreated` via `Win32Window.SetOwner` (`Engine.Frontend/Shell/PhotinoToolWindowFactory.cs:15-19`, `:58`, `:105-124`; `Engine.Frontend/Interop/Win32Window.cs:34-40`). There is no `Topmost`, forced focus, or new engine→editor coupling; native z-order is still a manual GUI check.
- Only the primary `ToolHost` header remains (`Engine.Frontend/frontend/src/components/ToolHost.jsx:13-22`, `:93-99`). The eight real tool bodies no longer nest a secondary `panel-header inline`; functional controls/status moved into existing rows: Console count (`Engine.Frontend/frontend/src/components/ConsoleTool.jsx:60-63`), Database selector/status (`DatabaseTool.jsx:419`, `:434`), Hierarchy status (`HierarchyTool.jsx:787`), Inspector status (`InspectorTool.jsx:409`), and Tilemap paint status (`Engine.Frontend/frontend/src/components/TilemapTool.jsx:318-320`). `PreferencesTool` and `InputActionsTool` already had no secondary header.
- Console message text uses a severity class from the existing `normalizeLevel` mapping (`ConsoleTool.jsx:13-19`, `:100`) with `.console-message.info/.warning/.error/.print` rules that leave timestamp/source styling distinct (`Engine.Frontend/frontend/src/styles.css:1733-1747`). Assets “Open containing folder” now calls the existing `files.reveal` command with the selected relative path (`Engine.Frontend/frontend/src/components/AssetsBrowserTool.jsx:381-386`).
- Enabling Tilemap paint sends `viewport.mode.set { mode: 'TilePaint' }` before `map.paint.mode.set { enabled: true }`; disabling stays inside the `!paintMode` branch (`Engine.Frontend/frontend/src/components/TilemapTool.jsx:157-165`). The fail-closed backend gate remains unchanged (`Editor.Backend/Maps/MapToolService.cs:41-54`).
- Verification is source-contract/generated-bundle/render-smoke evidence: focused tool contracts passed 8/8, `npm.cmd run build` emitted `RENDER SMOKE PASS`, and the full `Engine.Frontend.Tests` suite passed 322/322 ([Task 3 report](../.superpowers/sdd/2026-11-30-editor-qol-parity/task-3-report.md)). No mounted-React DOM test, GUI/saved-project/content-pipeline/pixel check, or WinForms parity percentage was claimed; see [Engine.Frontend/README.md](../Engine.Frontend/README.md), [10-known-issues.md](10-known-issues.md), and [14-alpha-todo.md](14-alpha-todo.md).

## 2. What the backend must own

| Responsibility | Current owner | Notes |
|---|---|---|
| Project context | `EngineContext` / `IEngineContext` (`Engine/Runtime/EngineContext.cs:13-43`); WinForms bridges through `Editor/Services/EditorContextManager.cs:10-27` | Injectable per session; static bridge remains for frozen WinForms code |
| Active scene | `IEngineContext.ActiveScene` (`Engine/Runtime/EngineContext.cs:23`, `:63`) + WinForms `EditorContextManager.ActiveLoadedScene` (`Editor/Services/EditorContextManager.cs:82`); React-facing subset is `EditorSceneSession` with one loaded scene (`Editor.Backend/Scenes/EditorSceneSession.cs:12-16`, `:30-81`) | The backend session owns a fresh headless `EngineContext`/`GameHost` per activation (`:115-162`, `:588-615`); it does **not** make `IEngineContext.ActiveScene` the shared source of truth, but it exposes a live viewport frame snapshot through `Editor.Backend/Viewport/EditorViewportFrameSource.cs:11-30` and `Editor.Backend/Scenes/EditorSceneSession.cs:589-627` for the frontend `GameHost` loop (`Engine.Frontend/Viewport/FrontendGame.cs:113-190`) |
| Selection | `Form1.cs:60-70`, `ComponentCardFactory.cs:14-29`; React-facing subset is one `string?` id in `SceneHierarchyDto`/`SelectionDto` (`Editor.Backend/Scenes/SceneHierarchyDtos.cs:12-20`, `Editor.Backend/Scenes/HierarchyCommands.cs:38-55`) | Explicit backend state (`Editor.Backend/Scenes/EditorSceneSession.cs:236-242`), now consumed by the React Inspector (`Engine.Frontend/frontend/src/components/InspectorTool.jsx:39-99`) and mirrored into native selection overlays/draggable gizmos (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:141-168`); still no dirty/undo selection UI |
| Dirty state | `Form1.NeedsToBeSaved` set from many places (`Form1.cs:78-92`, `:1110-1116`, `EditorInputService.cs:634-640`); the new backend has command-level transactions and dirty events (`Editor.Backend/Session/DirtyState.cs:18-31`, `Editor.Backend/Transactions/TransactionScope.cs:15-52`, `Editor.Backend/Commands/CommandDispatcher.cs:27`, `:82-94`) | WinForms direct dirty writes remain out of scope in the new host. |
| Play state | `EngineContext.PlayState` (`Engine/Runtime/EngineContext.cs:20`, `:60`); React-facing commands are `simulation.play`/`pause`/`stop` (`Editor.Backend/Scenes/SimulationCommands.cs:19-44`) | Per-session injectable state; Play saves the canonical scene and Stop reloads it (`Editor.Backend/Scenes/EditorSceneSession.cs:488-501`, `:537-572`), with native `SimulationStateChanged` delivery to the viewport (`Engine.Frontend/Shell/SimulationStateBridge.cs:23-56`); ECS system gating is staged |
| Databases / maps / files / input metadata | React-facing DTO services in `Editor.Backend/Databases/`, `Editor.Backend/Maps/`, `Editor.Backend/Files/`, `Editor.Backend/Input/` | All payloads are plain DTO strings/records; no live `Database`, `Map`, `Keys`, or filesystem object crosses the bridge (`Editor.Backend/Input/InputActionDto.cs:7-35`, `Editor.Backend/Files/ProjectFileDto.cs:8-12`) |
| Script build/reload | `ScriptCompiler`, `ScriptAssenblyManager`, `Form1.cs:173-249`, `:981-1030` | Long-running jobs with status events; not exposed in the React host |
| Content build | `Form1.cs:388-420` + `DynamicBuilder`; React host now uses `Editor.Backend/Content/EditorContentBuildService.cs:50-61`, `:94-127` | Automatically started after a successful project open by `Engine.Frontend/Host/EditorBackendHost.cs:223-248`, `:251-298`; failures are logged and do not block shell notification. No public build command or status event. The author's dev-branch pipeline owns `.mgcb` registration and XNB output; no React command edits those files |
| Simulation loop | `GameHost` (`Engine/Runtime/GameHost.cs:297-325`) with editor/Desktop renderers | Host-owned; the React host now drives it from `FrontendGame` with a lazy frame source, live input source, and renderer bridge (`Editor.Backend/Viewport/EditorViewportFrameSource.cs:11-30`, `Engine.Frontend/Program.cs:24`, `Engine.Frontend/Viewport/FrontendGame.cs:113-190`, `:259-285`) |
| Type discovery | Reflection over core + gameplay assemblies (`Form1.cs:1398-1588`, `:2063-2125`, `DatabaseViewer.cs:110-112`, `:305-337`) | Must stay backend-side |

## 3. DTO boundary rules

1. **Never send raw engine objects to React.** No `GameObject`, `GameComponent`, `Database`, `PropertyGrid`, or WinForms control instances.
2. **Flatten every reference to a stable token:**
   - GameObject → `Id` (Guid)
   - Component → owning GameObject `Id` + component type name
   - Database → name/ID/type; row → `AssetID`
   - GameEvent → target GameObject ID + component type name + method name
3. **Preserve the distinction between live identity and serialized format.** Serialization stores `$ref` dictionaries (`ComponentSerializer.cs:90-123`); DTOs should expose IDs plus display labels.
4. **Make property editing metadata-driven** (§4), because the WinForms inspector's semantics are more than "get value / set value".
5. **Expose long operations as commands with job/status events**, not blocking calls.

### Representative DTOs

```text
ProjectSummaryDto     { projectName, projectRoot, manifestPath, targetPlatforms, isLoaded }
ProjectStateDto       { project, activeScene, dirty, playState, selectedTileIndex,
                        availableComponentTypes, availableManagerTypes,
                        availableSystemTypes, availableDataComponentTypes,
                        fontChoices, databaseChoices }
SceneSummaryDto       { id, name, scenePath, activeMapIndex, mapNames }
SceneTreeDto          { roots: EntityNodeDto[] }
EntityNodeDto         { id, name, isActive, parentId, childIds, componentTypeNames }
ComponentDto          { ownerEntityId, typeName, displayName, properties: PropertyValueDto[] }
PropertyValueDto      { name, displayName, category, typeName, kind, value, readOnly, browsable,
                        allowedValues?: ReferenceChoiceDto[], elementType?: string,
                        count?: number,
                        referenceKind?: "entity"|"component"|"database"|"dataComponent"|
                                        "spriteFont"|"gameEventMethod"|"none" }
ReferenceChoiceDto    { id, displayName, detail, valueToken }
InspectorSelectionDto { selectedEntityId, selectedComponentTypeName, selectedProperty }
MapDto                { mapName, isEnabled, layerOrder, width, height, tileSize,
                        tileDatabaseName, tileSetPath, gridValues, tileDataBindings }
DatabaseSummaryDto    { name, databaseType, id }
DatabaseSchemaDto     { databaseType, columns, componentType }
DatabaseRowDto        { assetId, displayName, values }
ProjectFileNodeDto    { path, name, isDirectory, children, iconKind }
LogEntryDto           { id, timestamp, severity, message }
BuildResultDto        { success, outputLog, assemblyPath? }
SimulationStateDto    { running, paused, playState }
ViewportStateDto      { cameraPosition, cameraZoom, gizmoMode, selectedAxis,
                        selectedEntityId, selectedComponentTypeName, activeMapIndex }
```

**Landed subset (not the whole list above):** the hierarchy DTO is deliberately flat and ordered, not a nested `SceneTreeDto`. `SceneEntityDto` carries `id`, `parentId`, `order`, `depth`, `name`, `isActive`, and `componentTypeNames`; `SceneHierarchyDto` adds scene name/path, `isLoaded`, `status`, and the single `selectedId` (`Editor.Backend/Scenes/SceneHierarchyDtos.cs:3-18`). React derives the tree from that DTO; see §5 and the [frontend README](../Engine.Frontend/README.md).

## 4. The metadata-driven inspector

The WinForms inspector is a `PropertyGrid` wrapped by `FilteredPropertyWrapper` (`Editor/FilteredPropertyWrapper.cs:23-187`) plus roughly fifteen converters/descriptors in `Editor/PropertyWrappers/`. A React inspector needs an equivalent **schema** returned by the backend:

| Current mechanism | Metadata equivalent |
|---|---|
| `FilteredPropertyWrapper.cs:34-69` skips read-only/non-browsable and hides arbitrary class types unless approved | `readOnly`, `browsable`, `kind` flags on `PropertyValueDto` |
| `FilteredPropertyWrapper.cs:93-130` picks converters by name/type | `referenceKind` + `allowedValues` |
| `GameObjectReferenceConverter.cs:20-39` lists scene entities | choices with GameObject IDs |
| `ComponentReferenceConverter.cs:20-50` filters by assignability, displays `"Owner -> Component"` | choices with typed tokens |
| `DatabaseReferenceConverter` / `DatabaseReferenceDropdownConverter` / `DataComponentReferenceConverter` | database/row choices filtered by type |
| `GameEventConverter` + `GameEventPropertyDescriptor.cs:15-178` expands `GameEvent` into target object → component → method | nested property group with cascading choices |
| `InlineCollectionConverter` + `CollectionSizeDescriptor.cs:32-51` + `CollectionIndexDescriptor.cs:13-79` | `kind: collection`, `count`, `elementType`; resizing recreates arrays |
| `GameEventTypeConverter.cs` / `GameEventMethodConverter.cs` | method choices filtered to public, zero-arg, `void` |

**Side effects must be replicated backend-side:**

- Changing `DatabaseReference` clears `DataReference` (`FilteredPropertyWrapper.cs:174-179`).
- Changing a GameEvent target object clears component and method (`GameEventPropertyDescriptor.cs:79-87`).
- Changing collection size recreates arrays/lists (`CollectionSizeDescriptor.cs:32-51`).
- `ComponentSerializer` silently drops unsupported value types (`ComponentSerializer.cs:72-139`) — the metadata service should reject them up front.

There are currently **two** inspector-building paths (`Form1.cs:832-925` and `Form1.SceneHierarchy.cs:549-586`), and `ComponentCardFactory.cs:201-338` reflects into private `PropertyGrid` fields. A backend metadata service would eliminate both problems.

**Landed subset (`Working`):** `PropertySchemaService.GetSchema/GetValue/TrySetValue` reflect supported `ComponentSerializer` value kinds into `PropertySchemaDto`/`PropertyValueDto`, hide `[Browsable(false)]`, `[Ignore]`, and `[DatabaseIgnore]` members, and parse primitive/enum/Vector2 text with readable errors (`Editor.Backend/Properties/PropertySchemaService.cs:32-48`, `:50-89`, `:91-125`, `:127-199`, `:384-468`). `property.describe`, `property.get`, and `property.set` are registered with read/write permissions and `PropertyChanged` metadata (`Editor.Backend/Properties/PropertyCommands.cs:25-98`, `Engine.Frontend/Host/EditorBackendHost.cs:76-78`). `GameEvent` target → component → method choices and cascade clearing are landed through `property.get`/`property.set` (`Editor.Backend/Properties/PropertySchemaService.cs:328-347`, `Engine.Frontend/frontend/src/components/InspectorTool.jsx:19-22`, `:39-100`). Component add/remove is also landed: editable types require public parameterless constructors, `TransformComponent` is excluded, and mutations return a refreshed hierarchy (`Editor.Backend/Scenes/ComponentCommands.cs:11-97`, `Editor.Backend/Scenes/EditorSceneSession.cs:246-307`, `Engine.Frontend/frontend/src/components/InspectorTool.jsx:308-350`). General reference-choice discovery outside `GameEvent`, collection element editing, and arbitrary nested-object support remain open; `dataComponent` and `spriteFont` are metadata classifications only, while `DatabaseReference`/`Database` and other unsupported nested objects are omitted.

## 5. Command and event surface (proposed; navigation subset landed)

Commands below are the full proposed surface. The four landed navigation/read commands are listed after the table; the three landed property schema/read/write commands are described in [§4](#4-the-metadata-driven-inspector). See the cited implementations in [07-editor-internals.md](07-editor-internals.md) for the rest.

| Area | Commands |
|---|---|
| Project | `project.create`, `project.open`, `project.close` |
| Scene | `scene.new`, `scene.load`, `scene.save`, `scene.rename` |
| Hierarchy | `entity.create`, `entity.rename`, `entity.duplicate`, `entity.destroy`, `entity.reparent`, `entity.select` |
| Components | `component.add`, `component.remove`, `component.property.set` |
| Maps / tiles | `map.add`, `map.remove`, `map.select`, `map.update`, `map.tile.paint`, `map.tile.setDataComponent` |
| Managers / systems | `manager.add/remove`, `system.add/remove` |
| Databases | `database.select`, `database.row.add/update/remove`, `database.save`, `database.create` |
| Scripts / content | `scripts.build`, `scripts.hotReload`, `scripts.watch.start/stop`, `content.build` |
| Simulation | `simulation.play`, `simulation.pause`, `simulation.stop` (landed, with React Play/Pause/Stop controls and a live UIA smoke: `Engine.Frontend/frontend/src/components/EditorShell.jsx:116-141`, `:186-209`) |
| Project files | `files.list`, `files.createFolder`, `files.rename`, `files.delete`, `files.move`, `files.import`, `files.open`, `files.reveal` |
| Templates | `template.create`, `font.create` |
| Viewport | `viewport.setGizmoMode`, `viewport.focusSelected`, `viewport.camera.pan/zoom`, `viewport.selectAt` |
| Tools | `tools.open` (dockable hierarchy/database/tilemap/assets/inspector/console surfaces; the duplicate `project` surface is removed; animation surfaces are Alpha AX1 targets; particles and richer/advanced authoring are later Beta) |

### Landed navigation subset (`Partial`)

| Command | Output | Declared events | Permissions / metadata |
|---|---|---|---|
| `scene.list` | `SceneListDto` | none | `scene:read`; `Undoable: false`, `MutatesScene: false` |
| `scene.activate` | `SceneActivationDto` | `ActiveSceneChanged`, `SceneHierarchyChanged`, `SelectionChanged` | `scene:write`; `Undoable: false`, `MutatesScene: false` |
| `hierarchy.refresh` | `SceneHierarchyDto` | `SceneHierarchyChanged` | `scene:read`, `selection:read`; `Undoable: false`, `MutatesScene: false` |
| `selection.set` | `SelectionDto` | `SelectionChanged` | `selection:write`; `Undoable: false`, `MutatesScene: false` |

Definitions: `Editor.Backend/Scenes/SceneCommands.cs:29-76`, `Editor.Backend/Scenes/HierarchyCommands.cs:29-72`. The three new event constants live in `Editor.Backend/Events/EditorEventTypes.cs:5`, `:17-18`. `CommandDispatcher` publishes every declared event with the **command output** as payload and the command id as source (`Editor.Backend/Commands/CommandDispatcher.cs:74-93`); failures publish `CommandFailed` only (`Editor.Backend/Commands/CommandDispatcher.cs:107-112`). `scene.activate` rejects unknown/unreadable scenes without changing the current scene or selection and without success events (`Editor.Backend/Scenes/EditorSceneSession.cs:116-155`). The host constructs and wires the session (`Engine.Frontend/Host/EditorBackendHost.cs:49-90`, `:124-228`), and the Hierarchy manifest declares the same commands/events in `Engine.Frontend/tools/builtins/hierarchy/tool.json:8-9`; `Editor.Backend/Tools/BuiltInToolManifests.cs:20-22` is a legacy test descriptor, not the production manifest.

React subscribes to those three events, ignores payload as scene state, and re-queries `scene.list` + `hierarchy.refresh`; events from its own `scene.list`/`hierarchy.refresh`/`selection.set`/`entity.add`/`entity.delete`/`entity.reparent`/`entity.rename`/`entity.icon.set`/`entity.reorder` calls are ignored and overlapping refreshes are leading-edge only (`Engine.Frontend/frontend/src/components/HierarchyTool.jsx:4-30`, `:284-307`). It nests the flat DTO in the client: missing parents become roots, a visited set prevents cycles, and an unvisited pass ensures every entity is rendered once (`:57-138`, `:568-690`). `ToolHost` routes the Hierarchy id to the real tool (`Engine.Frontend/frontend/src/components/ToolHost.jsx:13-22`, `:89-104`), and the generated bundle contains it (`Engine.Frontend/wwwroot/index.html:17`). A controller live smoke exercised that bundle in Photino: the Level1 parent/child tree rendered, scene switching to Level2 replaced the tree, row selection and Clear Selection updated the footer, manual Refresh returned to `LIVE`, failed activation of `Missing.scene` kept the current tree and emitted no scene/selection success events while `Log.Error` appeared in the React Console, native close exited the host, and no duplicate query pair appeared while idle. There is still no `selection.get`, save, or undo UI.

### Landed command surface (complete catalog)

| Area | Command ids | Evidence / boundary |
|---|---|---|
| Scene / hierarchy / entities | `scene.list`, `scene.activate`, `hierarchy.refresh`, `selection.set`, `entity.add`, `entity.delete`, `entity.reparent`, `entity.rename`, `entity.reorder`, `entity.icon.get`, `entity.icon.set` | `Editor.Backend/Scenes/SceneCommands.cs:29-46`, `HierarchyCommands.cs:29-62`, `EntityCommands.cs:26-82`, `Editor.Backend/Settings/HierarchyOrderCommands.cs:25-61`, `EntityIconCommands.cs:26-115` |
| Properties | `property.describe`, `property.get`, `property.set` | `Editor.Backend/Properties/PropertyCommands.cs:25-98`; DTO-only values, no engine objects |
| Components | `component.types.list`, `component.add`, `component.remove` | `Editor.Backend/Scenes/ComponentCommands.cs:11-97`; constructible concrete types only, `TransformComponent` excluded; refreshed hierarchy returned |
| Databases | `database.create`, `database.describe`, `database.list`, `database.row.add`, `database.row.set`, `database.row.remove`, `database.save` | `Editor.Backend/Databases/DatabaseCommands.cs:34-109`; no CSV or schema-field editing |
| Maps / tiles | `map.list`, `map.select`, `map.tile.select`, `map.tile.size`, `map.tile.type.set`, `map.tile.custom-value.set`, `map.paint.mode.set`, `map.tile.paint`, `map.tile.value.set` | `Editor.Backend/Maps/MapCommands.cs:41-127`; no `map.save`; picker slicing is current, and a standalone sprite slicer is an open Alpha AX3 / A16 target ([14-alpha-todo.md](14-alpha-todo.md)) |
| Project / settings / files | `project.create`, `project.open`, `project.recent`, `project.delete`, `settings.load`, `settings.save`, `theme.preview.set`, `theme.preview.clear`, `files.list`, `files.createFolder`, `files.createFile`, `files.delete`, `files.rename`, `files.open`, `files.reveal`, `files.createTemplate` | `Editor.Backend/Projects/ProjectCommands.cs:29-96`, `Editor.Backend/Settings/SettingsCommands.cs:29-99`, `Editor.Backend/Files/ProjectFileCommands.cs:62-169`; preview commands are read-only and non-persistent, file paths are canonicalization-checked, and no `.mgcb` write exists |
| Simulation | `simulation.play`, `simulation.pause`, `simulation.stop` | `Editor.Backend/Scenes/SimulationCommands.cs:19-44`; native state bridge at `Engine.Frontend/Shell/SimulationStateBridge.cs:23-56` |
| Viewport / transforms | `viewport.mode.set`, `transform.translate`, `transform.scale`, `transform.size` | `Editor.Backend/Viewport/ViewportToolModeService.cs:15-54`, `Editor.Backend/Scenes/TransformCommands.cs:14-18`; source-contract coverage in `Engine.Frontend.Tests/EditorBackendHostTests.cs:108-114` |
| Input metadata | `input.actions.list`, `input.action.set`, `input.actions.save` | `Editor.Backend/Input/InputActionCommands.cs:30-89`; DTO strings only, no engine input object or event id |
| Tools / log / introspection | `tools.list`, `tools.open`, `tools.close`, `tools.reload`, `log.replay`, `command.describe` | `Editor.Backend/Tools/ToolCommands.cs:31-82`, `Editor.Backend/Logging/LogCommands.cs:18-28`, `Engine.Frontend/Host/EditorBackendHost.cs:85-124`, `:130-133` |

The eight manifests are `hierarchy`, `inspector`, `database`, `tilemap`, `console`, `input-actions`, `assets`, and `preferences` (`Editor.Backend/Tools/BuiltInToolIds.cs:7-25`, `Engine.Frontend/tools/builtins/`). The `project` tool was removed; Assets is the single file/browser surface. Assets uses the approved `files.*` command set with a metadata-only preview (`Engine.Frontend/tools/builtins/assets/tool.json:8-18`, `Engine.Frontend/frontend/src/components/AssetsBrowserTool.jsx:437-455`); no public file-content read command exists in Alpha. There are no `scripts.*` or `content.build` commands in this catalog.

Events pushed to the frontend (landed constants in `Editor.Backend/Events/EditorEventTypes.cs:5-26`; `ThemePreviewChanged` at `:20`):

```text
ActiveSceneChanged, CommandFailed, DatabaseChanged, DirtyStateChanged,
LogEntryReceived, MapPaintModeChanged, MapTileChanged, ProjectOpened,
ProjectCreated, ProjectDeleted, ProjectFilesChanged, PropertyChanged,
SceneHierarchyChanged, SelectionChanged, SettingsChanged, ThemePreviewChanged,
SimulationStateChanged, ToolOpened, ToolClosed, ToolsReloaded,
TransformChanged, ViewportModeChanged
```

Commands declare their emitted events, permissions, undo/dirty behavior, and input/output metadata; `CommandDispatcher` publishes declared events with the command output as payload and `CommandFailed` on error (`Editor.Backend/Commands/CommandDispatcher.cs:60-104`). The proposed event names in older prose above (for example `SceneLoaded`, `BuildCompleted`) are not registered constants.

### Tool framework (design)

The `tools.open` entry above is part of an approved tool framework, specified in [2026-11-25-react-editor-tool-framework-design.md](superpowers/specs/2026-11-25-react-editor-tool-framework-design.md). Built-in and third-party tools will use the same manifest, declarative-view/React surface, command metadata, and Create Tool wizard. Built-ins are reference implementations, not privileged panels.

Command metadata includes input/output schemas, permissions, emitted events, and undo/dirty behavior; the wizard that would generate views from it remains unimplemented. The tier-3 backend-command ABI is reserved, and the Alpha host does not load third-party handler assemblies. **Status:** the tool registry, manifest loader, command catalog, eight built-in manifests, generic declarative-view renderer, and every built-in React body are landed (`Engine.Frontend/Host/EditorBackendHost.cs:52-59`, `Editor.Backend/Tools/ToolManifestLoader.cs:6-10`, `Engine.Frontend/frontend/src/components/ToolHost.jsx:12-55`); tier-3 contributions are listed as unavailable without loading handlers (`Editor.Backend/Commands/CommandDispatcher.cs:128-182`). `views.json` is inert metadata for React tools. The manifest-driven view wizard remains design only.

## 6. Viewport strategies

The viewport is the hardest part. `MGWindowControl` is a WinForms `MonoGameControl` with gizmo input coupled to inspector selection (`EditorInputService.cs:150-271`, `:273-447`; `MGWindowControl.cs:128-155`, `:229-252`).

| Option | Description | Trade-off |
|---|---|---|
| **A. Native viewport host + backend** | Keep a small MonoGame host process/window; React sends commands via backend | Preserves existing rendering/gizmos; not truly embedded in the browser |
| **B. Port viewport to WebGL/canvas** | Reimplement grid, sprite, collider, transform gizmo, tile painting in TS | True web editor; significant work; must mirror `Camera2D`, `UISpace`, sorting |
| **C. Server-side frame streaming** | Render headlessly, stream frames | High complexity/latency; not recommended |

**Option A is the chosen Alpha approach** ([12-future-roadmap.md §4](12-future-roadmap.md)): a native `Game`-derived viewport window alongside the Photino UI window, with React panels talking to the console host over the message bridge. `Engine.Frontend` implements the two-window half: the launcher webview is navigated into editor mode (`Engine.Frontend/Shell/LauncherWindow.cs:114`), React reports the reserved center rectangle (`Engine.Frontend/frontend/src/components/EditorShell.jsx:95-131`, especially `:100-113`), and the host converts it to native placement (`Engine.Frontend/Shell/EditorShellController.cs:70-99`); the MonoGame window follows it as an owned Win32 window (`Engine.Frontend/Viewport/ViewportWindowCoordinator.cs:65-94`, `Engine.Frontend/Viewport/FrontendGame.cs:113-128`). It now renders the active engine scene through `GameHost` when a backend frame resolves (`Editor.Backend/Scenes/EditorSceneSession.cs:589-627`, `Engine.Frontend/Viewport/FrontendGame.cs:113-190`, `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`) and keeps themed placeholder geometry as the no-frame/failed-frame fallback (`Engine.Frontend/Viewport/FrontendGame.cs:259-285`, `:287-318`). Option B is not on the Alpha roadmap. The native viewport must preserve `UsedInEditor` play-mode gating and `Camera2D` (`Engine/Utilities/Camera2D.cs:14-48`) semantics; see [12-future-roadmap.md §3.7](12-future-roadmap.md). This host may also be able to replace `MockGame` as the content builder's `Game` reference, but that is external-pipeline validation only, not an Alpha work item or assumption.

**Landed viewport state (not full viewport parity):** play/pause/stop are command-backed; Play saves the canonical scene and Stop reloads it (`Editor.Backend/Scenes/EditorSceneSession.cs:488-501`, `:537-572`); a native `SimulationStateBridge` feeds the same `ViewportSimulationState` used by `FrontendGame`, and the React shell drives and displays mode changes (`Engine.Frontend/Shell/SimulationStateBridge.cs:23-56`, `Engine.Frontend/frontend/src/components/EditorShell.jsx:116-141`, `:186-209`). A live UIA smoke observed `EDITOR → PLAYING → PAUSED → PLAYING → EDITOR` (`.superpowers/sdd/phase5-6-alpha-completion/task-3.1-smoke.log`). Loaded-engine-scene rendering is now on the live path: the frame source snapshots host/session/scene/mode/content root (`Editor.Backend/Scenes/EditorSceneSession.cs:589-627`), the frontend drives `Update`/fixed ticks/`Render` (`Engine.Frontend/Viewport/FrontendGame.cs:113-190`, `:259-285`), and the renderer follows tilemaps → systems → world UI → screen UI while not playing (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`). Frontend camera panning is implemented via `ViewportCameraController` with right-drag and WASD/Arrow keys; the renderer and UI hit-testing use `SessionGlobals.EditorCamera` and the real `GraphicsDevice.Viewport` (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:44-50`, `:86-96`, `Engine/Runtime/SessionGlobals.cs:11-41`). Native selection overlays and draggable gizmos are landed in the current frame (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:141-168`, `Engine.Frontend/Viewport/ViewportGizmoController.cs:135-172`); the author reports them appearing and working, while a pixel-level acceptance artifact is not recorded. Live ECS system suppression remains staged (`ViewportSimulationState.ShouldRunSystem` is a gate with no frontend system host).

## 7. Decoupling prerequisites in `Engine.Core`

These changes to the engine are needed regardless of which frontend is used:

1. **Landed:** replace `EditorContextManager` in core with an injectable context. `IEngineContext`/`EngineContext` live in core and core no longer declares `EditorContextManager` (`Engine/Runtime/EngineContext.cs:13-41`; `Editor/Services/EditorContextManager.cs:10-17`).
2. **Landed:** database loading is explicit via `GameScene.Database` and `SceneSerializer.LoadScene(..., database: ...)` (`Engine/ECS/GameScene.cs:62-83`; `Engine/Serialization/SceneSerializer.cs:147-169`).
3. **Landed:** runtime entity ownership uses explicit `isRuntimeCreated` (`Engine/ECS/GameScene.cs:153-172`).
4. **Landed:** `GameHost` owns the frame loop and has been exercised without WinForms (`Engine/Runtime/GameHost.cs:297-325`); the new backend supplies its own `IFrameRenderer`/`IInputSource`.
5. **Landed:** `SessionGlobals` carries per-session input/camera/viewport; `Globals` is a compatibility shim (`Engine/Runtime/SessionGlobals.cs:11-41`).
6. **Still open:** content path conventions disagree between editor content build output, `Content.RootDirectory`, and `AssetManager` (`Editor/Form1.cs:335-336`, `:403`; `Engine/Utilities/AssetManager.cs:108-123`) — see [09-build-and-content.md](09-build-and-content.md). Gameplay script/output paths are now canonical (`Engine/Runtime/ProjectPaths.cs:10-43`).

## 8. Suggested migration sequence

```mermaid
flowchart LR
    S1["1. Injectable context/session (landed)"] -->
    S2["2. GameHost shared loop (landed)"] -->
    S3["3. Console host: shell + viewport + typed bridge + tool registry landed"] -->
    S4["4. Scene/selection DTOs + eleven tools + property metadata landed; build still open"] -->
    S5["5. React tool bodies landed; real docking/retirement later"] -->
    S6["6. Complete A12 acceptance, then retire WinForms"]
```

This supersedes the earlier "wrap WinForms first" idea. WinForms is being deprecated, not kept as a peer, so there is deliberately **no cross-process edit sync** — see [12-future-roadmap.md §1](12-future-roadmap.md). Steps 1–4 are landed (shell, viewport, typed bridge, dirty/undo, tool registry, DTO-backed scene/session, all eight built-in tools, and property metadata), plus a live engine-scene render path (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`) and an automatic backend content build on successful project open (`Engine.Frontend/Host/EditorBackendHost.cs:244-245`, `:251-298`); the persistent Viewport Tools bar and native selection overlays/draggable gizmos are landed, while public build services/jobs, tier-3 handler execution, and the declarative view wizard remain open; step 6 (retiring WinForms) is later replacement work, and Alpha A12 acceptance is still open because no saved-project pipeline smoke was performed.

## 9. Non-goals for the first React iteration

- Do not try to replace script compilation, assembly loading, or content building in the browser.
- Do not send live engine objects over the wire.
- Do not attempt a WebGL viewport before the command/event contract is stable.
- Do not preserve WinForms' inconsistent dirty tracking — replace it with explicit transactions.
- Do not load third-party backend command handlers in Alpha; reserve the ABI in the [tool framework design](superpowers/specs/2026-11-25-react-editor-tool-framework-design.md) only.
- Do not build live cross-process sync with WinForms; it is being deprecated, not maintained as a peer editor.

## Gotchas / Known Limitations

- The public engine-facing editor API for build jobs is still a proposal; the landed automatic build is a backend service triggered by the host, not a command or status API (`Editor.Backend/Content/EditorContentBuildService.cs:15-18`, `Engine.Frontend/Host/EditorBackendHost.cs:244-245`, `:251-298`). The DTO-backed scene session, 64 catalog commands, eight built-in tools, and component/property/entity/database/map/file/input/icon/order/settings-preview services are landed (`Editor.Backend/Scenes/EditorSceneSession.cs:12-16`, `Editor.Backend/Scenes/ComponentCommands.cs:11-97`, `Editor.Backend/Input/InputActionCommands.cs:30-89`, `Editor.Backend/Settings/EntityIconCommands.cs:26-115`, `Editor.Backend/Settings/SettingsCommands.cs:59-99`, `Engine.Frontend/Host/EditorBackendHost.cs:85-124`, `:130-133`), but this is not the full WinForms scene/inspector API.
- `Engine.Frontend` includes the shell/viewport, typed bridge, project/settings services, tool registry, tool windows, and all eleven built-in React tools; the native viewport renders the backend's active scene through `GameHost` when a frame exists and keeps placeholders only as the no-frame/failed-frame fallback (`Engine.Frontend/Viewport/FrontendGame.cs:259-285`, `:287-318`), and there is no WinForms coupling ([README](../Engine.Frontend/README.md)).
- Assets preview is metadata-only because no public file-content read command exists. Double-click navigates folders, activates registered `.scene` files, or shell-opens other files; right-click can also reveal a selected path in Explorer (`Editor.Backend/Files/ProjectFileCommands.cs:337-375`, `Editor.Backend/Scenes/SceneCommands.cs:38-59`). Input Actions are editor-owned DTO metadata and never change `InputManager`, gizmo modes, or gameplay bindings.
- Project-file and input-config paths are canonicalized including reparse points before read/write; links are hidden from `files.list` (`Editor.Backend/Files/ProjectFileCommands.cs:28-35`, `:421-435`, `:459-611`; `Editor.Backend/Input/InputActionCommands.cs:280-376`). No React command edits `.mgcb` files or content output paths.
- The WinForms FPS reference has no active source class in this checkout; the React FPS readout is an Alpha debug addition, and no other debug overlay is rendered.
- The two Blazor projects are game hosts; they provide no reusable editor service.
- `ProjectManifest.db` is version-1 JSON despite its extension (`Engine/Serialization/ProjectManifest.cs:42-118`, `Engine/Serialization/ProjectManifestSerializer.cs:13-67`).
- Type discovery requires loading gameplay assemblies; it cannot move to the browser. The gameplay assembly loads in the backend at project open and hot-swaps on `scripts.reloadTypes` through a collectible `AssemblyLoadContext` with `TypeResolver` preferred-assembly handover (`Editor.Backend/Scripts/GameplayScriptService.cs:109-292`, A29 in [14-alpha-todo.md](14-alpha-todo.md)).
- AI agents can drive the editor through the in-host command bridge: a local named pipe (`t2d-editor-ai-bridge`) accepting JSON-lines requests that dispatch through the real command catalog with all guards applied; `command.describe` serves discovery; opt-out via `T2D_DISABLE_AI_BRIDGE=1` (`Editor.Backend/Ai/AiCommandHost.cs:57`, `:181`; trust boundary: any local process may connect). The Beta backlog records the allowlist/auth-token follow-up and an MCP SDK wrapper over the same dispatcher.
- `ComponentSerializer` cannot represent arbitrary nested objects (`ComponentSerializer.cs:72-139`), so inspector schemas must stay within supported value kinds.
- Dirty state is currently set inconsistently (see §2), so a naively exposed `save` command would lose changes.
- `GameEvent` naming differs between editor converters (short vs full type names) though runtime accepts both (`Engine/Runtime/GameEvent.cs:52-54`) — the DTO contract should standardize on one.

## See also

- [01-architecture.md](01-architecture.md) — the intended separation and current leaks
- [07-editor-internals.md](07-editor-internals.md) — what the WinForms editor actually does
- [05-runtime.md](05-runtime.md) — the shared GameHost loop that the frontends delegate to
- [10-known-issues.md](10-known-issues.md) — issues that affect any new frontend
- [2026-11-25-react-editor-tool-framework-design.md](superpowers/specs/2026-11-25-react-editor-tool-framework-design.md) — approved tool framework design
- [14-alpha-todo.md](14-alpha-todo.md) — active task list for the current target, including host foundation closeout
- [11-health-todo.md](11-health-todo.md) — archived hardening pass, especially P2 decoupling
- [12-future-roadmap.md](12-future-roadmap.md) — chosen Photino/React host scope
