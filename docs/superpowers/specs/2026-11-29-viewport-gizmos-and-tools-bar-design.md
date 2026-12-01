# Viewport gizmos, tools bar, and WinForms play parity

**Status:** Approved · Implemented · **Owner:** Tesseract2D Alpha v1 · **Scope:** DesktopGL, 2D only, Photino/React shell, backend command layer, and native MonoGame viewport

## Problem

Selecting a `GameObject` in the React hierarchy currently changes only a backend string id (`Editor.Backend/Scenes/EditorSceneSession.cs:32`, `:291-297`). The native viewport frame carries `Host`, `Session`, `Scene`, play mode, and content root but no selection or tool mode (`Editor.Backend/Viewport/EditorViewportFrame.cs:11-16`), and `FrontendViewportRenderer` deliberately mirrors WinForms “minus its selection/gizmo overlays” (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:13-16`). The renderer already has the correct camera and viewport (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:44-50`) and `Camera2D` provides the inverse transform needed for handle hit-testing (`Engine/Utilities/Camera2D.cs:24-48`), but there is no gizmo controller, no mode command, and no way to drag translate/scale/size changes into ECS.

Input arbitration is also incomplete. Native tile painting is currently enabled by one backend boolean (`Editor.Backend/Maps/MapCommands.cs:368-373`) and forwarded to the viewport router (`Engine.Frontend/Viewport/ViewportTilePaintRouter.cs:42-68`), but `map.tile.paint` itself does not check that boolean (`Editor.Backend/Maps/MapCommands.cs:375-396`), closing the Tilemap tool does not clear it (`Editor.Backend/Tools/ToolSession.cs:162-191`), and the command dispatcher has no simulation-mode check (`Editor.Backend/Commands/CommandDispatcher.cs:33-105`). Play mode suppresses viewport paint input (`Engine.Frontend/Viewport/FrontendGame.cs:174-188`) but does not block commands dispatched from React.

Finally, Photino Play/Stop diverges from the frozen WinForms workflow. WinForms saves the canonical scene on Play and reloads it on Stop (`Editor/Form1.cs:2201-2212`, `:2226-2285`). Photino instead writes `Temp/SimulationSnapshot.scene` on first Play and restores that snapshot on Stop (`Editor.Backend/Scenes/EditorSceneSession.cs:462-489`, `:506-547`), so unsaved pre-play edits survive Stop and the project's saved scene is never refreshed.

## Decisions

- Add a persistent **Viewport Tools bar directly beneath the existing tool chips**, not a new built-in tool window and not a DOM overlay over the native viewport. The built-in tool count stays at eight (`Editor.Backend/Tools/BuiltInToolIds.cs:22-25`).
- Backend owns one authoritative viewport tool mode: `Translate`, `Scale`, `Size`, or `TilePaint`. React, the native viewport, and command gating all mirror it through `ViewportModeChanged`.
- Gizmo manipulation is **frontend-only input** with backend commands for ECS mutation. No `Engine/` source changes, no new engine→editor coupling, no zoom, no 3D, no WinForms changes.
- Tile painting is effective only when all three are true: mode is `TilePaint`, the Tilemap built-in tool is open, and the Tilemap paint toggle is on. The backend enforces this for every caller; the native router mirrors the effective value. The toggle is off by default and reset when the tool closes, the mode leaves `TilePaint`, or Play starts.
- Editing tools are disabled while mode is `Playing` and available again in `Editor` and `Paused`. Mutating and editor-only commands are rejected by the dispatcher while `Playing`; simulation controls and read-only commands remain available.
- Play/Stop will match WinForms exactly: every `simulation.play` serializes the live scene to the canonical active `.scene` path and sibling map YAML files, marks the scene clean, and Stop reloads that canonical scene. No `Temp/SimulationSnapshot.scene` is written.
- All frontend changes are rebuilt with `npm.cmd run build`; generated `frontend/dist/`, `wwwroot/index.html`, `theme.css`, and `EditorTheme.cs` remain build outputs and are never hand-edited.
- No commit, stage, push, pull, reset, clean, merge, PR, or worktree operation. HEAD remains `6ba8da0702bb4733784483ae5142592486ac34be` and the staged index stays empty.

## Design

### 1. Persistent Viewport Tools bar

`EditorShell` currently renders tool chips, Preferences, and simulation controls in one 44px flex row (`Engine.Frontend/frontend/src/components/EditorShell.jsx:170-225`; `Engine.Frontend/frontend/src/styles.css:1166-1168`, `:1190-1195`, `:1238-1278`). Restructure that row into a two-line `.filebar`:

- Line 1 keeps the existing `TOOLS` chips, Preferences button, and simulation controls unchanged in behavior.
- Line 2 is a `role="toolbar"` group labelled `Viewport tools` with four buttons: `Translate`, `Scale`, `Size`, `Tile Paint`. Each uses the existing `aria-pressed`/active-button pattern (`Engine.Frontend/frontend/src/components/ConsoleTool.jsx:80-93`, `Engine.Frontend/frontend/src/components/TilemapTool.jsx:313-325`) and shows the authoritative mode from `ViewportModeChanged`.
- The grid row height grows from `44px` to accommodate both lines; `.viewport-slot` is untouched, so the native SDL/DesktopGL HWND placement remains owned by `ViewportPlacement`/`ViewportWindowCoordinator` (`Engine.Frontend/Shell/ViewportPlacement.cs:5-8`, `Engine.Frontend/Viewport/ViewportWindowCoordinator.cs:62-95`). HTML `z-index` is never used to cover the native viewport.

The bar does **not** open a Photino tool window. `InputActionsTool` remains metadata-only: its service explicitly never changes gizmo behavior (`Editor.Backend/Input/InputActionCommands.cs:10-13`), so it is not reused as the mode router. No `tool.json` is added and the tool count remains eight.

Button state rules:

- `Translate`, `Scale`, and `Size` are disabled only while `simulationMode === 'Playing'`.
- `Tile Paint` is additionally disabled unless `tools.list` reports the `tilemap` tool as open (`Editor.Backend/Tools/BuiltInToolIds.cs:11`).
- The shell sends `viewport.mode.set { mode }` and refreshes from `ViewportModeChanged`; the native viewport receives the same event through a frontend state bridge analogous to `SimulationStateBridge` (`Engine.Frontend/Shell/SimulationStateBridge.cs:23-57`).

### 2. Authoritative mode and command gating

Add `Editor.Backend/Viewport/ViewportToolModeService.cs`:

- Holds a validated `ViewportToolModes` string (`Translate`, `Scale`, `Size`, `TilePaint`), defaulting to `Translate`.
- `Set(mode)` rejects unknown values and returns a DTO; no direct engine object is exposed.
- Registered commands: `viewport.mode.set`, `transform.translate`, `transform.scale`, `transform.size`. This raises the catalog from 59 to 63 ids (`Editor.Frontend/Host/EditorBackendHost.cs:83-105`).
- `viewport.mode.set` emits `ViewportModeChanged`, is `Undoable=false`, `MutatesScene=false`, and uses permission `viewport:write`.
- Transform commands emit `TransformChanged`, are `Undoable=false`, `MutatesScene=true`, and use permission `scene:write`. They resolve the live entity through the existing `EditorSceneSession.TryGetEntity` seam (`Editor.Backend/Scenes/EditorSceneSession.cs:629-644`) and mutate the corresponding `TransformComponent` properties (`Engine/ECS/Components/TransformComponent.cs:216-269`).

Extend `CommandMetadata` with an optional `RequiresEditorMode` flag, default `false` (`Editor.Backend/Commands/CommandMetadata.cs:5-13`). Set it on `viewport.mode.set`, `map.paint.mode.set`, `selection.set`, and tool lifecycle commands. `CommandDispatcher` consults a mode provider before invoking a handler and rejects with a new command error when `Playing && (metadata.MutatesScene || metadata.RequiresEditorMode)` (`Editor.Backend/Commands/CommandDispatcher.cs:33-105`). `simulation.play`, `simulation.pause`, `simulation.stop`, `command.describe`, and read/list commands remain available. Paused mode does not trigger the gate, matching the user's "unless paused" rule.

New event constants: `ViewportModeChanged` and `TransformChanged` (`Editor.Backend/Events/EditorEventTypes.cs:3-24`). `ViewportModeChanged` is also consumed by the paint coordinator in §5.

### 3. Selection-aware viewport frame and gizmo rendering

Extend `EditorViewportFrame` with `string? SelectedId` and `string GizmoMode` while preserving the single locked snapshot discipline in `EditorSceneSession.TryGetViewportFrame` (`Editor.Backend/Scenes/EditorSceneSession.cs:585-624`). No engine type crosses into a DTO.

`FrontendViewportRenderer` gains a `ViewportToolModeState` dependency and draws overlays inside the existing camera-transformed `SpriteBatch.Begin`/`try`/`finally`/`End` block (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:44-79`):

- Resolve the selected `GameObject` from `scene.Entities.GetSerializableEntities()` by GUID and read its `TransformComponent`.
- Compute the world-space bounds from `RenderTopLeft`, `Size`, and `Scale` (`Engine/ECS/Components/TransformComponent.cs:248-269`, `:320-323`).
- Draw a selection rectangle, pivot circle, and mode-specific handles using the existing `FillRect` helper (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:110-116`), with 1-pixel strokes compensated by `1 / Zoom` so handles stay visible.
- Draw overlays after world UI and before screen UI; tilemaps → systems → world UI → selection overlay → screen UI preserves the mandated render order. No additional `SpriteBatch.Begin` is introduced for overlays.
- Skip overlays while `PlayModeActive`, when no selected entity has a transform, or when mode is `TilePaint`.

Optional entity highlight and handles are purely visual in this step; mutation happens through the controller below.

### 4. Draggable gizmo controller and arbitration

Add `Engine.Frontend/Viewport/ViewportGizmoController.cs` and `ViewportGizmoInputSnapshot.cs`, following the injectable, MonoGame-free pattern used by paint and camera (`Engine.Frontend/Viewport/ViewportTilePaintController.cs:14-76`, `Engine.Frontend/Viewport/ViewportCameraController.cs:21-58`).

Inputs are: left-button pressed/current/previous pixel position, `Camera2D`, real `GraphicsDevice.Viewport`, selected transform bounds, current mode, and `Enabled = !PlayModeActive`. `Camera2D.ScreenToWorld` supplies world coordinates (`Engine/Utilities/Camera2D.cs:37-40`).

Behavior:

- On left-button rising edge, hit-test handles for the current mode. Translate uses X/Y axis handles, Scale uses right/bottom/corner handles, Size uses rectangle edge/corner handles. WinForms uses the same handle taxonomy (`Editor/MGWindow/Services/EditorInputService.cs:21-50`, `:273-447`).
- On drag, compute absolute target values from the initial world point and transform snapshot: translate writes `WorldPosition`; scale writes rounded/clamped `Scale`; size writes `Size` after dividing the world delta by scale, matching WinForms math (`Editor/MGWindow/Services/EditorInputService.cs:503-553`).
- Emit a `ViewportGizmoEditRequest` carrying one approved command id (`transform.translate`, `transform.scale`, or `transform.size`), the entity id, and the two absolute values. `Program` dispatches it through `host.Dispatcher`, as it already does for paint requests (`Engine.Frontend/Program.cs:47-59`).
- An active gizmo drag suppresses tile paint and camera pan for that frame. Right-button pan still works when no gizmo drag is active; WASD/Arrow pan continues to use the existing controller (`Engine.Frontend/Viewport/ViewportCameraController.cs:21-58`).
- Left-button presses that miss every gizmo handle do nothing unless mode is `TilePaint`; this removes accidental map edits from ordinary selection clicks.
- Play mode clears drag state and blocks gizmo, paint, and camera mutation. Paused mode permits all three.

`FrontendGame.Update` keeps the required order: placement/shutdown checks, editor input, `frame.Host.Update(deltaTime, callback)`, callback viewport sync/camera/fixed ticks, then systems. The existing `finally { End(); }` and no-scene placeholder path remain unchanged (`Engine.Frontend/Viewport/FrontendGame.cs:99-167`, `:190-213`).

### 5. Effective tile-paint gate

Give `MapToolService` access to `ToolSession`, `ViewportToolModeService`, and the simulation mode provider. Define:

```text
effectivePaintMode =
    requestedPaintMode
    && mode == TilePaint
    && ToolSession.IsOpen(BuiltInToolIds.Tilemap)
    && simulationMode != Playing
```

Enforcement:

- `map.paint.mode.set` stores only the requested boolean and emits `MapPaintModeChanged` with the effective boolean in `TilePickerDto.PaintMode` (`Editor.Backend/Maps/MapToolDto.cs:39-58`, `Editor.Backend/Maps/MapCommands.cs:407-432`).
- `map.tile.paint` and `map.tile.value.set` reject when the effective gate is false (`Editor.Backend/Maps/MapCommands.cs:375-405`). This closes both the native viewport path and the React manual paint form (`Engine.Frontend/frontend/src/components/TilemapTool.jsx:164-171`, `:301-312`).
- A `PaintModeCoordinator` subscribes to `ViewportModeChanged`, `ToolClosed`, and `SimulationStateChanged`; it resets the requested toggle and publishes `MapPaintModeChanged(false)` when leaving `TilePaint`, closing the Tilemap tool, or entering Play. Reopening Tilemap therefore starts with paint off.
- `ViewportTilePaintRouter` consumes only the effective `paintMode` (`Engine.Frontend/Viewport/ViewportTilePaintRouter.cs:42-68`). Its existing `MapTileChanged` fallback is removed so a picker refresh cannot re-enable paint while the tool is closed or the mode is wrong.

### 6. WinForms play parity

Add `EditorSceneSession.SaveActiveScene()`:

- Resolve the canonical path with `ResolveFullPath(_rootPath!, _activeScenePath!)`, create the directory if needed, and call `SceneSerializer.SaveScene(_host.Scene, fullPath)` (`Engine/Serialization/SceneSerializer.cs:74-141`). This also writes sibling map YAML files.
- Call `Dirty.MarkClean("simulation.play")` after a successful save (`Editor.Backend/Session/DirtyState.cs:26-32`). `DirtyState` is already created before `EditorSceneSession` in the composition root (`Engine.Frontend/Host/EditorBackendHost.cs:63-78`), so it can be injected without reordering.

Change `EditorSceneSession.Play()`:

- On every click from `Editor` or `Paused`, save the canonical scene first, then set `Playing`. This matches WinForms, where `SaveScene()` runs before `StartSimulation()` even when resuming from pause (`Editor/Form1.cs:2201-2212`).
- Do not write `Temp/SimulationSnapshot.scene` and remove the snapshot constant from the session (`Editor.Backend/Scenes/EditorSceneSession.cs:20`).
- Keep `SimulationStateDto.SnapshotPath` for wire compatibility but repurpose it to carry the canonical baseline path; docs will call it the baseline path, not a temp snapshot.

Change `EditorSceneSession.Stop()`:

- Load `_activeScenePath` through the existing `LoadHost`/`Commit` path (`Editor.Backend/Scenes/EditorSceneSession.cs:506-547`, `:780-829`). A load failure still leaves the current scene/mode intact and throws.
- Clear any baseline path and set `Editor`. Play-mode edits and paused edits made after the last Play click are discarded on Stop, as in WinForms.

### 7. Tests and generated output

RED→GREEN coverage will include:

- `ViewportToolModeService` tests for default, validation, event payload, and catalog metadata.
- `CommandDispatcher` tests proving mutating and `RequiresEditorMode` commands fail while `Playing` and succeed in `Editor`/`Paused`.
- `SimulationCommandsTests` proving canonical save on Play, re-save when resuming from Paused, dirty cleared, and Stop reloading the canonical scene while discarding play edits.
- `ViewportGizmoController` tests for each mode's hit-testing and drag math, tile-paint suppression during drag, camera-pan suppression during drag, and play-mode gating.
- `FrontendViewportRenderer` tests that selection/gizmo overlays use `SessionGlobals.EditorCamera` and the real viewport, stay inside the existing batch lifetime, preserve render order, and disappear while playing or in `TilePaint` mode.
- Tile-paint tests proving the backend rejects paint when the Tilemap tool is closed, the toggle is off, the mode is not `TilePaint`, or simulation is `Playing`; and that closing the tool resets the toggle.
- `EditorShell` source/bundle tests for the tools bar, four `aria-pressed` buttons, Tile Paint gating on Tilemap open, disablement while Playing, and `ViewportModeChanged` subscription.
- Catalog count updated deliberately from 59 to 63; tool count remains eight; existing tool-window, theme, settings, camera, paint, and live-viewport tests remain GREEN.

No hand edits to generated files. Frontend source changes are rebuilt with `npm.cmd run build`.

## Non-goals

- No new built-in tool id, `tool.json`, or separate Viewport Tools Photino window.
- No numeric transform fields in the bar; numeric editing remains the Inspector's `property.set` path (`Engine.Frontend/frontend/src/components/InspectorTool.jsx:301-328`).
- No selection changes from viewport clicks; hierarchy remains the selection source.
- No collider gizmos, camera zoom, runtime camera, or engine input abstraction changes.
- No WinForms changes, `GISM/`, `MockGame`, `.mgcb`, content output path, scene/entity DTO schema, or project manifest schema changes.
- No A12 acceptance claim. Saved-project pixel/content-pipeline smoke remains a manual GUI gate (`docs/14-alpha-todo.md:183-204`).

## Acceptance criteria

- Selecting a hierarchy entity draws a selection highlight and mode-appropriate handles in the native viewport using the same camera as the scene render.
- Translate, Scale, and Size handles can be dragged to mutate the selected `TransformComponent`; the edit marks the scene dirty and survives Inspector refresh.
- Viewport Tools buttons switch modes and stay in sync across shell, native viewport, and backend command gating.
- Tile painting requires Tile Paint mode, open Tilemap tool, and an on toggle; it is off after close/reset and blocked while `Playing`.
- While `Playing`, mode buttons, gizmo dragging, paint input, and mutating/editor-only commands are unavailable; while `Paused`, they are available.
- Play serializes the canonical scene and sibling maps and clears dirty; Stop reloads that canonical scene and discards edits made after Play.
- Full verification: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`, `git -c core.safecrlf=false diff --check`, Markdown link check, Impeccable changed-code detector, HEAD check, and staged-index check.

## Final verification

To be recorded after implementation in the SDD ledger and final verification log with exact commands, outputs, and exit codes. Until then this design makes no completion claim.
