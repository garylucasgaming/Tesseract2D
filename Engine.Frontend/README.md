# Engine.Frontend

**Status:** `Experimental` host foundation with a `Partial` landed React parity tool set. The shell adds no new engine-to-editor coupling and no `Engine/` source change; it uses `Engine.Core` types through `Editor.Backend` for the staged `GameSystem` gate, cameras, and DTO resolution. The frozen WinForms editor is untouched. The native viewport renders the backend's active scene through `GameHost` when a frame resolves and keeps themed placeholders only as the no-frame/failed-frame fallback (`Engine.Frontend/Viewport/FrontendGame.cs:259-318`); live ECS system gating is staged. The A12 content gate was accepted 2026-12-01; A14–A17 still carry DesktopGL/scratch/pixel verification. Theme preview and the 2026-11-30 QoL tool fixes are `Working` for source/generated contracts and `Partial` for WebView-dependent EyeDropper support and manual GUI checks (see [docs/08-react-editor-boundary.md](../docs/08-react-editor-boundary.md) and [docs/10-known-issues.md](../docs/10-known-issues.md)).

This project launches two coordinated native windows:

1. A Photino webview shell with the themed header bar, project context, tool chips, play/pause/stop controls, FPS readout, and a reserved center viewport slot; panels open as separate tool windows, including all twelve built-in tools: Hierarchy, Inspector, Database, Tilemap, Console, Input Actions, Assets, Preferences, Scripts, Managers & Systems, SpriteEditor, and Build (`Engine.Frontend/frontend/src/components/EditorShell.jsx:143-224`, `Engine.Frontend/frontend/src/components/ToolHost.jsx:13-22`).
2. A native MonoGame DesktopGL window that renders the active backend scene through `GameHost` (`Editor.Backend/Scenes/EditorSceneSession.cs:589-627`, `Engine.Frontend/Viewport/FrontendGame.cs:116-178`, `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`) and falls back to a themed placeholder grid/gizmo drawing only when no frame is available or a live draw fails (`Engine.Frontend/Viewport/FrontendGame.cs:258-283`, `:286-317`).

The MonoGame window's client area is measured and placed over the webview's center slot, follows the shell when it moves or resizes, hides when the shell is minimized, and closes with the shell. Ownership and placement interop is Windows-only and lives in this project; nothing is added to `Engine/`.

## Live viewport and automatic content build

**Status: `Working` for the source-derived frame path and build trigger; `Partial` for end-to-end pixel/pipeline proof.** The backend exposes a lazy snapshot of the active host, session, scene, play state, and `<content>/Bin/Content` root through `IEditorViewportFrameSource`/`EditorViewportFrameSource` (`Editor.Backend/Viewport/EditorViewportFrame.cs:11-16`, `Editor.Backend/Viewport/EditorViewportFrameSource.cs:11-30`, `Editor.Backend/Scenes/EditorSceneSession.cs:589-627`). `FrontendGame` resolves it each update/draw, drives `GameHost.Update`, fixed ticks, and `GameHost.Render`, and keeps placeholder geometry only for no-frame/failed-frame cases (`Engine.Frontend/Viewport/FrontendGame.cs:75-82`, `:116-145`, `:458-484`, `:486-517`). A long-lived `EditorViewportFrameRenderer` forwards `Render` without being cleared by host replacement (`Editor.Backend/Viewport/EditorViewportFrameRenderer.cs:12-32`), and `FrontendViewportRenderer` clears to the theme canvas, applies the editor camera, then draws tilemaps → systems → world UI → screen UI (with a separate `PointClamp` screen pass while playing) (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`). Both batches are closed in `finally` blocks, so a live draw failure cannot leave the shared `SpriteBatch` active before the placeholder fallback (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:48-76`, `Engine.Frontend/Viewport/FrontendGame.cs:258-283`, `:286-317`). The production host supplies `MonoGameInputSource` instead of the headless default (`Engine.Frontend/Program.cs:24`, `Editor.Backend/Scenes/EditorSceneSession.cs:36-40`, `:817-818`).

On a successful `ProjectOpened`/`ProjectCreated`, the host calls an injectable `EditorContentBuildService` that mirrors WinForms' `DynamicBuilder` arguments using manifest-aware `ProjectLayout` paths (`Engine.Frontend/Host/EditorBackendHost.cs:162-220`, `Editor.Backend/Content/EditorContentBuildService.cs:15-18`, `:50-61`, `:94-127`). The host coalesces requests per canonical project root and logs build failures without blocking shell notification (`Engine.Frontend/Host/EditorBackendHost.cs:51-63`, `:222-269`); there is no public `content.build` command and no React source change. The A12 content gate was accepted 2026-12-01 and A14–A17 were accepted 2026-12-04 (see [../docs/archive/14-alpha-todo.md](../docs/archive/14-alpha-todo.md)).

## Theme preview and editor QoL (2026-11-30)

**Status: `Working` for source/generated contracts; `Partial` for EyeDropper availability and manual GUI checks.** The backend registers read-only `theme.preview.set`/`theme.preview.clear` commands that emit `ThemePreviewChanged`, normalize `themeColors`, load settings, and never call `SaveAsync` (`Editor.Backend/Events/EditorEventTypes.cs:20`, `Editor.Backend/Settings/SettingsCommands.cs:59-99`, `:102-116`; catalog pin at `Engine.Frontend.Tests/EditorBackendHostTests.cs:100-101`, `:115-116`). `Program` reloads persisted settings on `SettingsChanged` but applies preview payloads through `FrontendThemeState.ApplyPreview`, which ignores payloads without a `themeColors` object (`Engine.Frontend/Program.cs:34-46`, `Engine.Frontend/theme/FrontendThemeState.cs:72-89`); the React shell applies only payloads that carry a `themeColors` property (`Engine.Frontend/frontend/src/components/EditorShell.jsx:70-75`). The Preferences manifest declares both commands and the event (`Engine.Frontend/tools/builtins/preferences/tool.json:8-9`).

`PreferencesTool` now uses a custom saturation/value field, hue slider, hex input, and optional EyeDropper (`Engine.Frontend/frontend/src/components/ColorPicker.jsx:12-26`, `:28-69`, `:79`, `:98-145`; `Engine.Frontend/frontend/src/color.js:7-14`, `:16-67`). Drafts apply locally and send debounced `theme.preview.set`; close without save sends `theme.preview.clear`; only `settings.save` persists a fresh full settings DTO (`Engine.Frontend/frontend/src/components/PreferencesTool.jsx:46-55`, `:85-95`, `:113-131`). The Save toolbar is pinned above the scrolling token grid (`Engine.Frontend/frontend/src/styles.css:3279-3294`). `window.EyeDropper` is WebView/browser-dependent and the button is explicitly disabled with a fallback title when unavailable (`ColorPicker.jsx:59-69`, `:136-145`). The pure color contract runs with `npm run test:color` (`Engine.Frontend/frontend/package.json:9`).

Tool windows now receive an optional owner handle from the shell and apply it on Photino `WindowCreated` through the existing Win32 owner setter, with no `Topmost` or forced focus (`Engine.Frontend/Shell/ToolWindowManager.cs:34`, `:44`; `Engine.Frontend/Program.cs:169-170`; `Engine.Frontend/Shell/PhotinoToolWindowFactory.cs:15-19`, `:58`, `:105-124`; `Engine.Frontend/Interop/Win32Window.cs:34-40`). The tool batch keeps only the primary `ToolHost` header (`Engine.Frontend/frontend/src/components/ToolHost.jsx:13-22`, `:93-99`), colors Console message text by normalized severity (`Engine.Frontend/frontend/src/components/ConsoleTool.jsx:13-19`, `:100`; `Engine.Frontend/frontend/src/styles.css:1733-1747`), wires Assets reveal to `files.reveal` (`Engine.Frontend/frontend/src/components/AssetsBrowserTool.jsx:381-386`), and selects `TilePaint` before enabling map paint while leaving the backend gate fail-closed (`Engine.Frontend/frontend/src/components/TilemapTool.jsx:157-165`; `Editor.Backend/Maps/MapToolService.cs:41-54`). Verification is source/generated-bundle contracts plus `npm.cmd run build` render smoke, not mounted React, GUI, saved-project, or pixel acceptance.

## Run

```powershell
dotnet run --project Engine.Frontend/Engine.Frontend.csproj
```

The self-contained webview HTML is checked in at `Engine.Frontend/wwwroot/index.html`, so running the host does **not** require Node or npm. Windows/WebView2 must be available, as with the Photino shell.

## Build and test

```powershell
dotnet build Engine.Frontend/Engine.Frontend.csproj
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build.ps1
```

`scripts/build.ps1` builds `Engine.Frontend` and runs `Engine.Frontend.Tests` alongside the maintained DesktopGL targets (`scripts/build.ps1:23-78`). Run the suites themselves for current results; totals are not repeated here. The frontend Node color contract is `npm run test:color` (`Engine.Frontend/frontend/package.json:9`). The frontend total includes `ToolStaysOpenAndDispatchesWhenNativeWaitReturnsImmediately` (`Engine.Frontend.Tests/ToolWindowManagerTests.cs:127-154`), the editor minimum-size contract (`Engine.Frontend.Tests/ShellOptionsTests.cs:46-50`), the generated-bundle resize contract (`Engine.Frontend.Tests/ResizeCssTests.cs:10-72`), and per-tool bundle/source tests (`SimulationControlsBundleTests.cs:21-77`, `InputActionsBundleTests.cs:41-119`, `AssetsBrowserBundleTests.cs:1-293`, `ConsoleParityBundleTests.cs`, `InspectorBundleTests.cs`, `DatabaseToolBundleTests.cs`, `TilemapBundleTests.cs`, `ProjectToolRemovalTests.cs`, `HierarchyEditBundleTests.cs`, `EntityIconBundleTests.cs`, `PreferencesPreviewContractTests.cs`, `ThemePreviewWiringTests.cs`, `ToolWindowOwnerWiringTests.cs`, `ToolHeaderAndCommandContractTests.cs`).

## Scene and Hierarchy surface

`Editor.Backend` owns one editable active scene at a time through `EditorSceneSession`; only DTOs leave the backend (`Editor.Backend/Scenes/EditorSceneSession.cs:12-16`, `:30-81`, `:95-106`). Four navigation/read commands are registered (`Editor.Backend/Scenes/SceneCommands.cs:29-76`, `Editor.Backend/Scenes/HierarchyCommands.cs:29-72`):

| Command | Output | Declared events | Metadata |
|---|---|---|---|
| `scene.list` | `SceneListDto` | none | `Undoable: false`, `MutatesScene: false`, `scene:read` |
| `scene.activate` | `SceneActivationDto` | `ActiveSceneChanged`, `SceneHierarchyChanged`, `SelectionChanged` | `Undoable: false`, `MutatesScene: false`, `scene:write` |
| `hierarchy.refresh` | `SceneHierarchyDto` | `SceneHierarchyChanged` | `Undoable: false`, `MutatesScene: false`, `scene:read`, `selection:read` |
| `selection.set` | `SelectionDto` | `SelectionChanged` | `Undoable: false`, `MutatesScene: false`, `selection:write` |

`CommandDispatcher` publishes each declared event with the command output as payload (`Editor.Backend/Commands/CommandDispatcher.cs:74-93`); failures publish `CommandFailed` instead (`Editor.Backend/Commands/CommandDispatcher.cs:107-112`). The event names are defined in `Editor.Backend/Events/EditorEventTypes.cs:5-26` (including `ThemePreviewChanged` at `:20`), and the on-disk Hierarchy manifest declares the eleven current commands and five events (`Engine.Frontend/tools/builtins/hierarchy/tool.json:7-9`); the legacy compiled `Editor.Backend/Tools/BuiltInToolManifests.cs` is test-only and is not the production source.

Settings are schema v2 (`Editor.Backend/Settings/UserSettingsDto.cs:5`, `Editor.Backend/Settings/UserSettingsService.cs:13`). `LastUsedSceneByProject` uses case-insensitive project-root keys, v1/missing maps normalize to an empty map, and last-used scene paths live in editor settings rather than the project manifest (`Editor.Backend/Settings/UserSettingsDto.cs:21-22`, `Editor.Backend/Settings/UserSettingsService.cs:130-158`, `:163-175`, `:251-268`).

The scene catalog comes from `ProjectInfoDto.RegisteredScenes`; project open prefers a still-registered saved last-used scene, otherwise startup. Absolute `ProjectService` startup paths are normalized against the project root (`Editor.Backend/Scenes/EditorSceneSession.cs:617-638`). Activation loads a fresh headless host, clears selection on success, and persists last-used only after success; unknown or unreadable scenes keep the current scene/selection, emit no success events, and log `Log.Error` through `LogBridge` (`:115-162`, `:588-615`).

The React tool receives a **flat, ordered** DTO — `id`, `parentId`, `order`, `depth`, `name`, `isActive`, `componentTypeNames` — and builds the tree client-side: missing parents become roots, a visited set prevents cycles, and a final pass renders every entity once (`Editor.Backend/Scenes/SceneHierarchyDtos.cs:3-18`, `Engine.Frontend/frontend/src/components/HierarchyTool.jsx:57-139`). Selection is a single `string | null`; there is no dirty or undo UI. The 2026-11-28 pass added expand/collapse chevrons, drag/drop reparent with self/descendant guards, and a context menu (`Engine.Frontend/frontend/src/components/HierarchyTool.jsx:118-138`, `:491-563`, `:570-635`). Sibling order is applied server-side from editor settings and `entity.reorder` adds a before/after insertion line for valid sibling drops (`Engine.Frontend/frontend/src/components/HierarchyTool.jsx:356-368`, `:499-586`). `Engine.Frontend/frontend/src/components/ToolHost.jsx:3-20`, `:67-115` routes `toolId === 'hierarchy'` to the real tool, and the generated inlined bundle contains the inlined build (`Engine.Frontend/wwwroot/index.html:17`). See [08-react-editor-boundary.md](../docs/08-react-editor-boundary.md) for the remaining backend boundary.

## Input Actions surface

`input-actions` is a built-in React tool routed by stable id in `frontend/src/components/ToolHost.jsx`
and manifested at `tools/builtins/input-actions/tool.json`. It edits the engine's runtime
binding file `Content/GameplayInput.inputactions` (YAML v2) through the
`GameplayInputActionMapSerializer`: eleven `input.*` commands (`input.actions.list`,
`input.action.add/remove/rename/setType/setProperties`, `input.binding.add/remove`,
`input.overrides.get/clear`, `input.monitor.poll`); all payloads are DTO
strings/lists, and no engine input object crosses the bridge. The old editor-owned
`Content/InputActions.json` flow is retired. The tool has Actions and Monitor tabs,
keyboard/mouse listen mode in the webview, gamepad listen via backend poll, conflict
warnings, and reads/clears the user override profile `Config/InputActionOverrides.yaml`.
This tool does not change gizmo modes or gameplay behavior.

## Built-in tools (all landed)

The production manifests live in `tools/builtins/<id>/tool.json`; ids are pinned by `Editor.Backend/Tools/BuiltInToolIds.cs:7-25` and `ToolHost` routes each id to its React body (`frontend/src/components/ToolHost.jsx:3-20`, `:67-115`). Most tools declare a practical `defaultGeometry` used only when no saved geometry exists; Input Actions keeps Photino's host default (`Editor.Backend/Tools/ToolSession.cs:51-64`, `:89-121`). Stale persisted `project` ids are pruned by settings normalization (`Editor.Backend/Settings/UserSettingsService.cs:163-216`). Assets is the single file/browser surface.

**Tool-window placement and z-order.** Every built-in tool window persists its placement: the host seeds the persisted-tool gate with all loaded built-in manifest ids (`EditorBackendHost.cs:90-101`), so window geometry survives restarts for the workspace tools (`BuiltInToolIds.All`) that reopen at startup and for the on-demand editors (`project-settings`, `curve-editor`, `chiptune`, …) alike; a reopen without explicit geometry restores the last closed placement instead of the manifest default (`Editor.Backend/Tools/ToolSession.cs`, `Open`). On-demand editors do not auto-reopen at startup — only the workspace twelve do. Native z-order is Win32: `ToolWindowManager.KeepBelow` re-inserts the viewport below the bottom-most tool after activation, and a `window-control` `raise` gesture from a tool header (or the host-level `ToolWindowManager.Raise(id)`) lifts an open tool above its siblings via `Win32Window.Raise` (`Interop/Win32Window.cs`). Two hard limits remain: React DOM can never overlay the native viewport or a native tool window (platform fact, not a bug), and relative stacking order between multiple open tools is not persisted across restarts — they reopen in restore order.

| Id | React body | Commands / notes |
|---|---|---|
| `hierarchy` | `HierarchyTool.jsx` | scene/entity/selection navigation and editing; `surface: declarative` in the manifest is inert because `ToolHost` routes by id |
| `inspector` | `InspectorTool.jsx` | `property.describe/get/set`, GameObject + component cards, `GameEvent` cascade |
| `database` | `DatabaseTool.jsx` | seven `database.*` commands; no CSV or schema-field editing |
| `tilemap` | `TilemapTool.jsx` | nine `map.*` commands with a clean select/size/type/custom-value/paint-mode split, data-URL tilesheet picker, DTO/event-gated viewport painting; no `map.save` |
| `console` | `ConsoleTool.jsx` | `log.replay`, filter/search/level controls; FPS readout is rendered by the shell, not the tool |
| `input-actions` | `InputActionsTool.jsx` | three DTO-only `input.*` commands; no engine input semantics change |
| `assets` | `AssetsBrowserTool.jsx` | Explorer tree/breadcrumbs, approved `files.*` commands, `scene.activate` for `.scene`, OS open/reveal, C# templates; metadata-only preview |

The 2026-11-28 Track 2 tilemap pass separated tile-type binding (`map.tile.type.set`) and per-tile custom values (`map.tile.custom-value.set`) from size and grid-cell writes, added non-mutating `map.paint.mode.set`/`MapPaintModeChanged`, and made native paint start disabled behind `ViewportTilePaintRouter` (`Editor.Backend/Maps/MapCommands.cs:41-127`, `Editor.Backend/Events/EditorEventTypes.cs:10`, `Engine.Frontend/Viewport/ViewportTilePaintController.cs:40-58`, `Engine.Frontend/Viewport/ViewportTilePaintRouter.cs:42-84`). The generated bundle was rebuilt with `npm.cmd run build`, and its tilemap labels/overlay/toggle are guarded by `Engine.Frontend.Tests/TilemapBundleTests.cs:141-211`; the viewport now renders the live scene when a frame resolves (`Editor.Backend/Viewport/EditorViewportFrameSource.cs:25-29`, `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`), with placeholders retained only for the no-frame/failed-frame fallback (`Engine.Frontend/Viewport/FrontendGame.cs:259-318`).

Three React-only behaviors sit behind the same command bridge: tilesheet clicks dispatch non-mutating `map.tile.select` and the picker initializes from the returned DTO (`Editor.Backend/Maps/MapCommands.cs:57-67`, `Editor.Backend/Maps/MapToolDto.cs:39-58`, `Engine.Frontend/frontend/src/components/TilemapTool.jsx:23-58`, `:136-138`, `:277`); each `tool-content` panel is bounded with a 4px bottom inset on its inner scroll region (`Engine.Frontend/frontend/src/styles.css:1702-1709`, `:1958-1972`, `:2350-2360`, `:2510-2523`, `:3072-3081`); and sibling order lives in editor settings, not scene data (`Editor.Backend/Settings/UserSettingsDto.cs:35-36`, `HierarchyOrderService.cs:20-141`, `HierarchyOrderCommands.cs:25-61`). The generated bundle was rebuilt only with `npm.cmd run build`; source-contract tests cover the drag insertion line because no JS DOM runner exists.

`views.json` remains inert metadata for React tools. The Create Tool wizard is implemented as `frontend/src/components/CreateToolWizard.jsx` (opened from the shell's `New Tool…` button as the built-in `tool-wizard` tool window — not a modal; it writes project-local manifests through `tools.create` and opens them with `tools.open`), while executable tier-3 handlers remain design only. See [docs/08-react-editor-boundary.md](../docs/08-react-editor-boundary.md) for the full DTO/command/event boundary.

## Theme

`theme/theme.json` is the single source for the synthwave/vaporwave palette. Generate both outputs with:

```powershell
node Engine.Frontend/tools/generate-theme.mjs
```

That writes:

- `frontend/src/generated/theme.css` — CSS custom properties for the webview.
- `theme/EditorTheme.cs` — MonoGame `Color` constants and layout values for the native viewport.

The shell adds a runtime semantic layer on top of those generated primitives: `--bg-void`, `--bg-base`, `--bg-panel`, `--bg-surface`, `--bg-input`, `--border-muted`, `--border-subtle`, `--neon-cyan/magenta/purple/green/amber/red`, `--glow-cyan/magenta/green/amber/red`, `--font-ui`, and `--font-mono` (`frontend/src/styles.css:5-36`). Inactive containers and inputs use muted borders; focus, hover, and selection move to cyan with a glow. The 2026-12-02 shell pass chamfers simulation, viewport, tool-chip, and selected-hierarchy controls with a masked `::before` edge (`styles.css:3497-3563`), colors active simulation states green/amber/red (`frontend/src/components/EditorShell.jsx:393-408`; `styles.css:3630-3661`), adds glass tool panels (`styles.css:3707-3720`), inspector card accents and diamond boolean toggles (`styles.css:3722-3796`), hierarchy tree guides (`styles.css:602-606`), and mono/tabular telemetry (`styles.css:3798-3810`). A 2026-12-03 follow-up restored the original high-saturation synthwave primitives, raised the cyan/magenta/pink glow tokens to `0.55/0.5/0.45` (`tools/generate-theme.mjs:47-52`), and added layered four-stop bloom primitives plus `drop-shadow` filter aliases for hero neon (`styles.css:3829-3847`). A later 2026-12-03 pass rolls that chamfer/glass/bloom language out to the launcher and every tool window: launcher panels and recent cards get glass surfaces, action buttons and per-tool controls get the masked chamfer edge with cyan/red/pink semantics, tool headers match the shell, inputs bloom cyan on focus, checkbox booleans become diamonds, and table headers/telemetry adopt the mono/uppercase hierarchy (`styles.css:3822-4244`). Open tool chips render as active and a second click on the chip closes that tool (`EditorShell.jsx:282-296`; `styles.css:3605-3619`). The launcher, editor shell, and every tool window run chromeless: the React header is the title bar, with minimize/maximize/close buttons, a native drag surface, and edge grips reported to C# through `window-control` messages (`Engine.Frontend/frontend/src/windowControls.js`, `Engine.Frontend/Shell/WindowControl.cs`; `styles.css:4247-4511`).

Regenerate the checked-in webview bundle after changing the theme or React shell:

```powershell
cd Engine.Frontend/frontend
npm install
npm run build
```

The Vite build is inlined into `Engine.Frontend/wwwroot/index.html` so Photino can load it from disk without a local server.

## Layout

| Path | Role |
|---|---|
| `Program.cs` | Initializes the backend host, starts the launcher window, and starts the dedicated MonoGame viewport thread on demand. |
| `Host/EditorBackendHost.cs` | Composition root; registers scene/hierarchy/entity-icon commands, loads or clears the backend scene session from project events (`Engine.Frontend/Host/EditorBackendHost.cs:51-108`, `:162-220`), exposes the viewport frame source (`:76-77`, `:128`), and triggers a backend content build after successful open (`:215-216`, `:222-269`). |
| `Shell/LauncherWindow.cs` | Owns the launcher webview, navigates it into editor mode, and routes resize/move/web messages. |
| `Shell/EditorShellController.cs` | Tracks editor activation, first viewport slot, placement refresh, minimize/restore, and close. |
| `Shell/WindowBroadcaster.cs` | Snapshots native send targets under a lock and invokes them outside it. |
| `Shell/ToolWindowManager.cs`, `Shell/ToolWindowLifetime.cs` | Own one webview per built-in tool on the Photino message-loop thread, cancel queued starts when a tool closes first, pump one message-loop pass to present the secondary WebView, and do not retire a live tool when Photino's `WaitForClose()` returns before the native close signal (`Engine.Frontend/Shell/ToolWindowManager.cs:100-119`, `:264-284`); explicit cancels, replacements, and the native closing handler still release the lifetime. The close waiter reports geometry captured by the closing handler without reading native properties off-thread (`:331-355`). A regression test covers a native wait that returns immediately (`Engine.Frontend.Tests/ToolWindowManagerTests.cs:127-154`, `:304-331`). |
| `Shell/IToolWindowFactory.cs`, `Shell/PhotinoToolWindowFactory.cs` | Isolate the native Photino surface behind a seam; the handle exposes `IsClosed`, UI-thread `CapturedGeometry`, presentation pumping, and close waiting (`Engine.Frontend/Shell/IToolWindowFactory.cs:22-49`, `Engine.Frontend/Shell/PhotinoToolWindowFactory.cs:22-86`, `:126-186`). |
| `Host/NativeToolClosePublisher.cs` | Dispatches generation-scoped `tools.close` for a native close; no-op closes emit no duplicate event (`Engine.Frontend/Host/NativeToolClosePublisher.cs:7-41`). |
| `Shell/EditorSessionLifetime.cs` | Coordinates one-shot editor-close and host-return shutdown. |
| `Shell/WindowControlMessage.cs`, `Shell/WindowControl.cs` | Parse and apply the in-app title-bar gestures (`drag`, `minimize`, `maximize`, `close`, edge `resize`, state query) that replace the native frame on every chromeless Photino window. |
| `Shell/ViewportSlotMessage.cs` | Parses the center-slot rectangle reported by React. |
| `Shell/ViewportPlacement.cs` | Converts webview-relative slot offsets to screen coordinates using the shell's client origin, not its outer window location. |
| `Viewport/FrontendGame.cs` | Drives `GameHost` from a lazy backend frame and registers the live renderer (`Engine.Frontend/Viewport/FrontendGame.cs:75-82`, `:116-178`); placeholder drawing is the no-frame/failed-frame fallback (`:458-484`, `:486-517`). |
| `Viewport/FrontendViewportRenderer.cs` | Live engine frame renderer: theme clear, editor camera, tilemaps, systems, world UI, and screen UI (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`). |
| `Viewport/ViewportWindowCoordinator.cs` | Hands shell occlusion/placement requests to the viewport thread and sets Win32 ownership. |
| `Viewport/ViewportRenderState.cs` | Thread-safe handle and shutdown handoff. |
| `Interop/Win32Window.cs` | Win32 owner/show/hide calls, client-rectangle placement, and the chromeless frame helpers: taskbar visibility, `HTCAPTION` drag, custom monitor-work-area maximize/restore, and pointer-driven `MoveWindow` resize sessions (`Engine.Frontend/Interop/Win32Window.cs:164-380`). |
| `Interop/SdlWindow.cs` | Resolves MonoGame's SDL window to a Win32 HWND and sizes/borders it. |
| `frontend/src/windowControls.js`, `frontend/src/components/WindowControls.jsx`, `WindowResizeGrips.jsx` | Browser-side title bar: drag/minimize/maximize/close, maximized-state subscription, and eight edge/corner resize grips. |
| `frontend/` | React/Vite launcher, editor shell, and per-tool webview source. |
| `frontend/src/components/HierarchyTool.jsx` | Real Hierarchy tool: scene dropdown, refresh, single selection, nested tree with cycle protection, drag/drop reparent, context menu, editor-only entity icons, and event-driven refresh (`Engine.Frontend/frontend/src/components/HierarchyTool.jsx:57-139`, `:141-277`, `:343-450`, `:498-676`). |
| `wwwroot/index.html` | Built, self-contained webview content generated only by `npm.cmd run build`; the current inlined build contains all twelve React tool bodies, the R2 resize CSS, and the Track 3 icon picker (`Engine.Frontend/frontend/src/components/ToolHost.jsx:13-22`; `Engine.Frontend/wwwroot/index.html:17`). |

## Entity icons (`Working` for editor-only metadata)

Hierarchy icons are user settings, not scene data. `UserSettingsDto.EntityIconsByScene` is keyed by normalized scene path and entity id (`Editor.Backend/Settings/UserSettingsDto.cs:24-29`), and `UserSettingsService.Normalize` sanitizes stored keys and file names without touching the filesystem (`Editor.Backend/Settings/UserSettingsService.cs:174`, `:271`). `EntityIconService` owns the only filesystem boundary: custom images must be top-level files in `<projectRoot>/Editor/Icons`, use `.png`/`.jpg`/`.jpeg`/`.gif`/`.webp`, stay under 256 KiB, avoid reparse points and subdirectories, and pass a magic-byte MIME check before a data URL is returned (`Editor.Backend/Settings/EntityIconService.cs:10`, `:138-215`, `Editor.Backend/Settings/EntityIconDto.cs:46-53`, `:116-143`). A missing or invalid stored image returns `imageIssue` and leaves settings unchanged.

`entity.icon.get` returns `{ scenePath, icons, images }` for the active scene; `entity.icon.set` requires an active-scene entity, performs a full assignment replacement, writes settings only, emits `SettingsChanged`, and declares `Undoable=false`/`MutatesScene=false` (`Editor.Backend/Settings/EntityIconCommands.cs:26-115`). Both commands canonicalize GUID entity ids while preserving non-GUID keys; both ids, the event, and the required settings permissions are declared in `tools/builtins/hierarchy/tool.json:7-9` and its README. React renders authored inline SVG or validated data URLs, loads the scene-wide map with a stale-response token, and writes through the same command (`Engine.Frontend/frontend/src/components/HierarchyTool.jsx:9-17`, `:198`, `:253-261`, `:369-381`, `:641-737`; `Engine.Frontend/frontend/src/styles.css:386-522`). No engine or scene DTO or manifest schema was added; the native viewport now has a live engine-scene path (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:41-78`) with placeholders only as the no-frame/failed-frame fallback (`Engine.Frontend/Viewport/FrontendGame.cs:258-283`, `:286-317`). Behavior is guarded by C# source-contract tests (`Engine.Frontend.Tests/EntityIconBundleTests.cs:11-44`, `Editor.Backend.Tests/EntityIconCommandsTests.cs:80-250`) because no JS DOM runner exists.

## Resize behavior

**Status: `Working` for the narrow resize paths below; the shell remains `Experimental` overall.** The native editor floor is the single `300x220` value exposed by `ShellOptions.EditorMinSize` (`Engine.Frontend/Shell/ShellOptions.cs:25`) and assigned to Photino's `MinSize` on the UI thread in `LauncherWindow.ActivateEditor` (`Engine.Frontend/Shell/LauncherWindow.cs:111`). The value is pinned by `EditorMinSizeAllowsParkedWindow` (`Engine.Frontend.Tests/ShellOptionsTests.cs:46-50`).

Console lines shrink and wrap through `minmax(0, 1fr)` message tracks, `min-width: 0`, and `overflow-wrap: anywhere` (`Engine.Frontend/frontend/src/styles.css:1197-1205`, `:1715-1718`). Both console containers scroll vertically only (`Engine.Frontend/frontend/src/styles.css:1197-1203`, `:1715-1717`). Below 560px wide or 420px tall, the compact breakpoint collapses shell rows and hides the header, filebar/tool chips, status footer, and viewport placeholder (`Engine.Frontend/frontend/src/styles.css:2200-2210`); these render in `EditorShell.jsx:143-163`, `:165-210`, `:212-225`, and `:227-231`. Tool panels additionally fill their slot with `height: 100%`/`min-height: 0`, and the inspector, database, tilesheet, and asset-tree scroll regions reserve a 4px bottom inset (`Engine.Frontend/frontend/src/styles.css:1702-1709`, `:1958-1972`, `:2350-2360`, `:2510-2523`, `:3072-3081`). Selector-scoped tests read the shipped inlined bundle (`Engine.Frontend/wwwroot/index.html:17`, `Engine.Frontend.Tests/ResizeCssTests.cs:10-72`), so a stale generated artifact fails the suite.

A controller live smoke exercised the rendered behavior with UIA plus `GetWindowRect`/`MoveWindow`: the temp `supernewtest` project opened, native editor resizes to 900x600 and 300x220 landed at those exact bounds, a 150-character `Missing.scene` error (`Editor.Backend/Scenes/EditorSceneSession.cs:132-145`) was generated via Hierarchy and replayed into the Console tool (`Engine.Frontend/frontend/src/components/ConsoleTool.jsx:47-59`), the native Console resized to 300x220, all 14 UIA text elements stayed within `window right + 2px` (0 violations in the live smoke), and header/tool/status elements were hidden at 300x220 and visible again after restore to 1280x800. This does not add viewport aspect-ratio or project-resolution behavior. See [../docs/archive/14-alpha-todo.md](../docs/archive/14-alpha-todo.md) for the completed viewport aspect-ratio work and [../docs/archive/15-beta-todo.md](../docs/archive/15-beta-todo.md) for the closed Beta v1 queue (archived 2026-12-13).

## Window chrome (`Working` for source/bundle contracts, `Partial` for GUI)

All three surfaces — launcher, editor shell, and tool windows — are created with `.SetChromeless(true)` (`Engine.Frontend/Shell/LauncherWindow.cs:54`, `Engine.Frontend/Shell/PhotinoToolWindowFactory.cs:40`). The native OS title bar is gone, so each React header supplies the caption: `WindowControls.jsx` renders minimize/maximize/close, `Launcher.jsx`/`EditorShell.jsx` treat the header as the drag handle, and `ToolHost.jsx` overlays a `.window-drag-region`. `WindowResizeGrips.jsx` adds eight 5px/10px pointer-capture grips because a chromeless `WS_POPUP` has no thick resize frame.

The page sends `{"type":"window-control",...}` envelopes rather than bridge commands, because backend commands carry no sender-window context. `WindowControlMessage.TryParse` validates them and `WindowControl.TryHandle` dispatches to `Win32Window`: `ReleaseCapture` + `WM_NCLBUTTONDOWN/HTCAPTION` for drag, `ShowWindow(SW_MINIMIZE)` for minimize, a custom work-area maximize with a saved floating restore rectangle (Photino's chromeless frame cannot be reliably OS-zoomed), `PostMessage(WM_CLOSE)` for close, `SetWindowPos(HWND_TOP)` without move/size for `raise` (tool-window headers send it on pointer-down so a partly covered tool lifts above its sibling tool windows; it cannot put DOM over a native window), and snapshot-plus-`MoveWindow` sessions for resize (`Engine.Frontend/Interop/Win32Window.cs:164-380`). Maximize replies with `{"type":"window-state","maximized":…}` so the glyph swaps to restore. The shell is marked `WS_EX_APPWINDOW` (`Win32Window.ShowInTaskbar`) so a chromeless popup still has a taskbar button; tool windows stay out of the taskbar and remain owner-bound. `ToolWindowManager.OnMessage` consumes window-control messages before the bridge, and `IToolWindowHandle.HandleWindowControl` gives every tool the same behaviour (`Engine.Frontend/Shell/ToolWindowManager.cs:372-389`, `Engine.Frontend/Shell/IToolWindowFactory.cs:22`, `:61`).

The compact breakpoint hides the editor header at ≤560px wide or ≤420px tall, so a floating `.window-compact-chrome` cluster keeps the controls reachable. Geometry persistence stores the floating restore rectangle when a window closes maximized, and `Win32Window.ClearFrameState` drops per-window frame state after capture. Covered by `Engine.Frontend.Tests/WindowControlTests.cs` (parsing, edge masks, zero-handle no-op, tool-surface consumption); pixel-level drag/resize/maximize behavior is still a manual GUI check, and the shipped bundle is regenerated by `npm.cmd run build`.

## Current limits of this spike

- The native viewport now renders the backend's live `GameScene` through `GameHost` (`Engine.Frontend/Viewport/FrontendGame.cs:116-178`); the DTO-backed backend session remains the source of that scene, not an in-process WinForms viewport.
- The typed command/event bridge, dirty state, transactions, tool registry, and all twelve built-in React tools now exist; the persistent Viewport Tools bar and native selection overlays/draggable gizmos are landed, while public script/content build-job commands and retiring WinForms remain open.
- No engine→editor coupling.
- No WinForms changes.
- No `MockGame` changes.
- Separate built-in tool windows exist; real docking is still absent.
- No GISM, 3D, networking, Lua, or mobile targets.
