# Viewport Gizmos and Tools Bar Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add selection-aware draggable viewport gizmos with a persistent shell tools bar, enforce mode-aware editing gates, and restore WinForms save-on-Play/reload-on-Stop behavior in the Photino editor.

**Architecture:** Backend owns a validated viewport tool mode and a dispatcher-level play-mode guard; the shell mirrors that mode in a second filebar row while the native viewport mirrors it for rendering and input. Gizmo interactions are pure frontend controllers that emit approved backend transform commands, keeping engine types inside the backend/frontend composition roots. Tile paint and Play/Stop semantics become backend-authoritative and WinForms-compatible.

**Tech Stack:** .NET 8, C#, MonoGame/DesktopGL, Photino, React 18, YamlDotNet, xUnit, npm/Vite.

**Spec:** [2026-11-29-viewport-gizmos-and-tools-bar-design.md](../specs/2026-11-29-viewport-gizmos-and-tools-bar-design.md)

## Global Constraints

- DesktopGL, 2D only; no 3D, networking, Lua, Vulkan, mobile, or WebGPU work.
- WinForms is frozen; read it only as the behavioral reference. Do not modify `Editor/`.
- `Engine/` (Engine.Core) is unchanged; no new engine→editor coupling and no new static bridge.
- Do not touch `GISM/` or alter `MockGame` behavior.
- Do not modify `.mgcb`, content output paths, scene/entity DTO schemas, or project manifest schema.
- The catalog changes from **59** to **63** ids; the built-in tool count stays **8** and no new `tool.json` is added.
- Frontend source changes must be rebuilt with `npm.cmd run build`; never hand-edit `Engine.Frontend/wwwroot/index.html`.
- Generated outputs (`frontend/dist/`, `wwwroot/index.html`, `theme.css`, `EditorTheme.cs`) are build outputs only.
- Preserve update order `GameHost.Update` → input → scene managers → callback/fixed ticks → systems; preserve render order tilemaps → systems → world UI → screen UI and `finally { End(); }`.
- Preserve camera batching, tile-paint input, no-scene fallback, SDL/Win32 viewport ownership, and shutdown polling.
- No commit, stage, push, pull, reset, clean, merge, PR, or worktree operation.
- HEAD must remain `6ba8da0702bb4733784483ae5142592486ac34be`; `git diff --cached --name-only` must stay empty.
- Use TDD: write test, observe RED, implement minimal code, observe GREEN, record evidence. Try a fresh subagent per task first; if it returns BLOCKED/NEEDS_CONTEXT or cannot produce observed RED/GREEN after one full attempt, continue that task natively and record it.
- Evidence workspace: `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/`.

## Review Focus

- **Play clicked from Paused must re-save the canonical scene** — a reasonable person expects the new baseline to include paused edits; pinned in Task 2's `SavesCanonicalSceneWhenResumingFromPause`.
- **Tile Paint must fail closed when Tilemap closes, mode changes, or Play starts** — pinned in Task 3's backend gate tests and `PaintModeCoordinatorTests`.
- **A gizmo drag must not paint a tile or move the camera** — pinned in Task 5's `ViewportGizmoControllerTests`.
- **Disabled React buttons are not enough: backend must reject edits while Playing** — pinned in Task 1's `CommandDispatcherTests`.
- **No scene, no selected entity, or stale selection after reload must not crash rendering/input** — pinned in Task 5's `FrontendViewportRendererTests` and `ViewportGizmoControllerTests`.

---

### Task 1: Backend mode, transform commands, and play-mode gate

**Files:**
- Create: `Editor.Backend/Viewport/ViewportToolModeService.cs`
- Create: `Editor.Backend/Viewport/ViewportToolModes.cs`
- Create: `Editor.Backend/Viewport/ViewportModeDto.cs`
- Create: `Editor.Backend/Scenes/TransformCommands.cs`
- Create: `Editor.Backend/Session/EditorModeGuard.cs`
- Modify: `Editor.Backend/Commands/CommandMetadata.cs:5-13`
- Modify: `Editor.Backend/Commands/CommandDispatcher.cs:1-105`
- Modify: `Editor.Backend/Commands/CommandErrors.cs`
- Modify: `Editor.Backend/Events/EditorEventTypes.cs:3-24`
- Modify: `Editor.Backend/Scenes/EditorSceneSession.cs:43-45`
- Modify: `Editor.Backend/Scenes/HierarchyCommands.cs:29-72`
- Modify: `Editor.Backend/Tools/ToolCommands.cs:31-104`
- Modify: `Engine.Frontend/Host/EditorBackendHost.cs:63-105`
- Test: `Editor.Backend.Tests/ViewportToolModeServiceTests.cs`
- Test: `Editor.Backend.Tests/TransformCommandsTests.cs`
- Test: `Editor.Backend.Tests/CommandDispatcherTests.cs`
- Test: `Engine.Frontend.Tests/EditorBackendHostTests.cs:108-109`

**Interfaces:**
- Consumes: `EditorSceneSession.TryGetEntity(string, out GameObject?)` from `Editor.Backend/Scenes/EditorSceneSession.cs:629-644`; `TransformComponent.WorldPosition`, `Size`, `Scale` from `Engine/ECS/Components/TransformComponent.cs:216-269`.
- Produces:
  - `ViewportToolModes.Translate = "Translate"`, `Scale`, `Size`, `TilePaint`; `ValidModes` in that order.
  - `ViewportModeDto(string Mode)` serialized with camelCase output.
  - `ViewportToolModeService.Set(string mode) -> ViewportModeDto`; `Mode -> string`.
  - Transform command payloads are `{ entityId, x, y }`; no extra DTO type is introduced.
  - `EditorModeGuard(Func<string> simulationModeProvider)` with `IsPlaying -> bool`; the dispatcher applies `metadata.MutatesScene || metadata.RequiresEditorMode`.
  - `CommandMetadata(..., bool Undoable, bool MutatesScene = true, bool RequiresEditorMode = false)`.
  - `CommandErrors.EditorCommandBlocked`.

- [x] **Step 1: Write the failing tests**

Add tests with these exact assertions:

```csharp
[Fact]
public void SetRejectsUnknownMode()
{
    var service = new ViewportToolModeService();
    Assert.Throws<InvalidOperationException>(() => service.Set("Rotate"));
    Assert.Equal(ViewportToolModes.Translate, service.Mode);
}

[Fact]
public void TransformTranslateWritesWorldPosition()
{
    // arrange: open temp project, create scene entity with TransformComponent at (4, 8)
    var result = Dispatch("transform.translate", new { entityId, x = 10f, y = 20f });
    Assert.True(result.Success);
    Assert.Equal(new Vector2(10f, 20f), transform.WorldPosition);
}

[Fact]
public void DispatcherBlocksMutatingCommandsWhilePlaying()
{
    // arrange: guard provider returns SimulationModes.Playing
    var result = dispatcher.DispatchAsync(ValidMutatingRequest()).GetAwaiter().GetResult();
    Assert.False(result.Success);
    Assert.Equal(CommandErrors.EditorCommandBlocked, result.ErrorCode);
}

[Fact]
public void DispatcherAllowsReadOnlyCommandsWhilePlayingAndEditorOnlyCommandsWhilePaused()
{
    // assert read-only command succeeds while Playing
    // assert RequiresEditorMode command succeeds while Paused
}
```

Update `EditorBackendHostTests` expected ids to include `viewport.mode.set`, `transform.translate`, `transform.scale`, `transform.size` and change `Assert.Equal(59, ...)` to `Assert.Equal(63, ...)`.

- [x] **Step 2: Run the tests to observe RED**

Run:

```powershell
dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --filter "FullyQualifiedName~ViewportToolModeServiceTests|FullyQualifiedName~TransformCommandsTests|FullyQualifiedName~CommandDispatcherTests"
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter "FullyQualifiedName~EditorBackendHostTests.Catalog"
```

Expected: FAIL with missing types/commands, `Expected 59`, or blocked-command assertions not satisfied. Save output to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-1-red-evidence.log`.

- [x] **Step 3: Implement the backend surface**

- Add the four mode constants and a service that validates before mutating.
- Register commands with metadata: `viewport.mode.set` (`viewport:write`, `ViewportModeChanged`, non-mutating, `RequiresEditorMode=true`); transform commands (`scene:write`, `TransformChanged`, `MutatesScene=true`).
- Transform command contract: `transform.translate` receives absolute world X/Y and sets `WorldPosition`; `transform.scale` receives absolute scale X/Y, rounds them, and clamps both to a minimum of 1; `transform.size` receives absolute size X/Y and rounds them. The gizmo controller computes drag results using WinForms math from `Editor/MGWindow/Services/EditorInputService.cs:503-553`, then sends those final values.
- Add `RequiresEditorMode` to `CommandMetadata`; set it on `viewport.mode.set`, `map.paint.mode.set`, `selection.set`, and tool lifecycle commands.
- Add `EditorSceneSession.SimulationMode` getter guarded by `_frameLock`, and inject `EditorModeGuard` into `CommandDispatcher`. In `DispatchAsync`, reject when `IsPlaying && (metadata.MutatesScene || metadata.RequiresEditorMode)` before invoking the handler.
- Add `ViewportModeChanged` and `TransformChanged` constants to `EditorEventTypes`.

- [x] **Step 4: Run the tests to observe GREEN**

Run the Step 2 commands.

Expected: all focused tests PASS; then run `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj` and `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj` and expect full GREEN. Save output to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-1-green-evidence.log`.

- [x] **Step 5: Record evidence (do not commit)**

Write `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-1-report.md` with files changed, observed RED/GREEN commands and counts, and `SPEC`/`QUALITY` concerns. Do not stage or commit; verify HEAD and staged index remain invariant.

---

### Task 2: WinForms play parity

**Files:**
- Modify: `Editor.Backend/Scenes/EditorSceneSession.cs:20`, `:36-41`, `:462-547`, `:671-675`
- Modify: `Editor.Frontend/Host/EditorBackendHost.cs:63-78`
- Test: `Editor.Backend.Tests/SimulationCommandsTests.cs`

**Interfaces:**
- Consumes: `DirtyState.MarkClean(string)` from `Editor.Backend/Session/DirtyState.cs:26-32`; `SceneSerializer.SaveScene(GameScene, string)` from `Engine/Serialization/SceneSerializer.cs:74-141`.
- Produces:
  - `EditorSceneSession(UserSettingsService settings, Func<IInputSource>? inputSourceFactory = null, DirtyState? dirty = null)`.
  - `EditorSceneSession.SimulationMode -> string`.
  - `EditorSceneSession.SaveActiveScene()` (internal) writing the canonical active scene path and sibling maps.
  - `SimulationStateDto.SnapshotPath` now carries the canonical baseline path; no temp file is written.

- [x] **Step 1: Write the failing tests**

Add to `SimulationCommandsTests.cs`:

```csharp
[Fact]
public void SavesCanonicalSceneOnPlayAndMarksClean()
{
    // arrange: scratch project with edited transform and dirty state true
    var before = File.ReadAllText(canonicalScenePath);
    Dispatch("simulation.play");
    Assert.NotEqual(before, File.ReadAllText(canonicalScenePath));
    Assert.False(dirty.IsDirty);
    Assert.Equal(canonicalScenePath, state.SnapshotPath);
}

[Fact]
public void SavesCanonicalSceneWhenResumingFromPause()
{
    // arrange: play, pause, mutate transform again, then play
    Dispatch("simulation.play");
    Dispatch("simulation.pause");
    Dispatch("transform.translate", pausedEdit);
    Dispatch("simulation.play");
    Assert.Contains(pausedEditValue, File.ReadAllText(canonicalScenePath));
}

[Fact]
public void StopReloadsCanonicalSceneAndDiscardsPlayEdits()
{
    // arrange: play, mutate live transform, stop
    Dispatch("simulation.stop");
    Assert.True(session.TryGetEntity(entityId, out var entity));
    Assert.Equal(prePlayValue, entity!.GetComponent<TransformComponent>()!.WorldPosition);
}
```

- [x] **Step 2: Run the tests to observe RED**

Run:

```powershell
dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --filter "FullyQualifiedName~SimulationCommandsTests"
```

Expected: FAIL because Play still writes `Temp/SimulationSnapshot.scene`, dirty stays true, and resume-from-pause does not re-save. Save to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-2-red-evidence.log`.

- [x] **Step 3: Implement canonical save/reload**

- Inject optional `DirtyState` into `EditorSceneSession`; pass `Dirty` from `EditorBackendHost`.
- Add `SaveActiveScene()` using `ResolveFullPath(_rootPath!, _activeScenePath!)`, `Directory.CreateDirectory`, and `SceneSerializer.SaveScene`. Call `_dirty?.MarkClean("simulation.play")` after success.
- In `Play()`, call `SaveActiveScene()` for every transition from `Editor` and from `Paused`; set `SnapshotPath` to the canonical path; never write `Temp/SimulationSnapshot.scene`.
- In `Stop()`, restore from `_activeScenePath` through `LoadHost`/`Commit`; preserve the existing failure behavior. Clear the baseline and set `Editor` on success.
- Leave `SimulationStateDto` unchanged for wire compatibility and update comments to say baseline path.

- [x] **Step 4: Run the tests to observe GREEN**

Run the Step 2 command, then the full `Editor.Backend.Tests` suite. Expected: all PASS. Save to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-2-green-evidence.log`.

- [x] **Step 5: Record evidence (do not commit)**

Write `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-2-report.md`. Verify HEAD and staged index remain invariant.

---

### Task 3: Effective tile-paint gate

**Files:**
- Modify: `Editor.Backend/Maps/MapCommands.cs:39`, `:99-109`, `:232-240`, `:368-432`
- Create: `Editor.Backend/Maps/PaintModeCoordinator.cs`
- Modify: `Editor.Backend/Tools/ToolSession.cs:68`
- Modify: `Engine.Frontend/Host/EditorBackendHost.cs:76-102`
- Modify: `Engine.Frontend/Viewport/ViewportTilePaintRouter.cs:42-68`
- Test: `Editor.Backend.Tests/MapCommandsTests.cs`
- Test: `Editor.Backend.Tests/PaintModeCoordinatorTests.cs`
- Test: `Engine.Frontend.Tests/ViewportTilePaintRouterTests.cs`

**Interfaces:**
- Consumes: `ViewportToolModeService.Mode`; `ToolSession.ListWindows()` from `Editor.Backend/Tools/ToolSession.cs:68`; `EditorSceneSession.SimulationMode` from Task 2.
- Produces:
  - `ToolSession.IsOpen(string id) -> bool`.
  - `MapToolService` becomes `internal` (from `private nested`) so the coordinator can reset it; its constructor becomes `MapToolService(EditorSceneSession session, ToolSession tools, ViewportToolModeService modes)`.
  - `MapToolService.EffectivePaintMode -> bool` computed as `requested && mode == TilePaint && ToolSession.IsOpen(BuiltInToolIds.Tilemap) && simulationMode != Playing`.
  - `MapCommands.Register(CommandCatalog catalog, EditorSceneSession session, ToolSession tools, ViewportToolModeService viewportModes)`.
  - `PaintModeCoordinator(EventBus bus, MapToolService service, ToolSession tools, ViewportToolModeService modes, EditorSceneSession session) : IDisposable`.

- [x] **Step 1: Write the failing tests**

Add tests asserting:

```csharp
[Fact]
public void PaintRejectedWhenTilemapToolClosed()
{
    // enabled toggle true, mode TilePaint, tool closed
    var result = Dispatch("map.tile.paint", cell);
    Assert.False(result.Success);
    Assert.Equal(CommandErrors.EditorCommandBlocked, result.ErrorCode);
}

[Fact]
public void PickerReportsEffectivePaintMode()
{
    // enabled true, mode Translate => payload.paintMode == false
    Assert.False(payload.GetProperty("paintMode").GetBoolean());
}

[Fact]
public void ClosingTilemapResetsRequestedPaintMode()
{
    // publish ToolClosed(tilemap)
    Assert.False(service.EffectivePaintMode);
    Assert.False(lastMapPaintModeChangedPayload.paintMode);
}

[Fact]
public void RouterIgnoresPaintModeFromMapTileChanged()
{
    // raise MapTileChanged with paintMode true while tool closed
    Assert.False(controller.Enabled);
}
```

- [x] **Step 2: Run the tests to observe RED**

Run:

```powershell
dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --filter "FullyQualifiedName~MapCommandsTests|FullyQualifiedName~PaintModeCoordinatorTests"
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter "FullyQualifiedName~ViewportTilePaintRouterTests"
```

Expected: FAIL because the backend currently ignores the gate and the router treats `MapTileChanged.paintMode` as authority. Save to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-3-red-evidence.log`.

- [x] **Step 3: Implement the effective gate**

- Add `ToolSession.IsOpen` from `ListWindows()`.
- Inject `ToolSession`, `ViewportToolModeService`, and `EditorSceneSession` into `MapToolService`; compute `EffectivePaintMode`; reject `Paint` and `SetValue` when false; return effective mode from `Picker` and `SetPaintMode`.
- Add `PaintModeCoordinator` subscribing to `ViewportModeChanged`, `ToolClosed`, and `SimulationStateChanged`; reset requested mode and publish `MapPaintModeChanged(false)` when leaving `TilePaint`, closing `tilemap`, or entering `Playing`.
- Remove `paintMode` handling from `ViewportTilePaintRouter`'s `MapTileChanged` branch; keep only `MapPaintModeChanged` and malformed-payload tolerance.
- Keep `map.paint.mode.set` non-mutating with `RequiresEditorMode=true`.

- [x] **Step 4: Run the tests to observe GREEN**

Run the Step 2 commands, then full `Editor.Backend.Tests` and `Engine.Frontend.Tests`. Expected: all PASS. Save to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-3-green-evidence.log`.

- [x] **Step 5: Record evidence (do not commit)**

Write `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-3-report.md`. Verify HEAD and staged index remain invariant.

---

### Task 4: Persistent Viewport Tools bar

**Files:**
- Modify: `Engine.Frontend/frontend/src/components/EditorShell.jsx:14-61`, `:101-119`, `:170-225`
- Modify: `Engine.Frontend/frontend/src/styles.css:1164-1195`, `:1238-1282`
- Test: `Engine.Frontend.Tests/EditorShellToolsBarTests.cs`
- Generated by `npm.cmd run build`: `Engine.Frontend/frontend/dist/`, `Engine.Frontend/wwwroot/index.html`

**Interfaces:**
- Consumes: `viewport.mode.set` and `ViewportModeChanged` from Task 1; `tools.list` `isOpen` field; `SimulationStateChanged` mode.
- Produces: shell state `viewportMode` and functions `setViewportMode(mode)`, `isViewportModeDisabled(mode)`.

- [x] **Step 1: Write the failing source-contract tests**

Assert the source contains:

```text
const [viewportMode, setViewportMode] = useState('Translate')
envelope.name === 'ViewportModeChanged'
sendCommand('viewport.mode.set', { mode })
aria-label="Viewport tools"
aria-pressed={viewportMode === 'Translate'}
disabled={simulationMode === 'Playing' || (mode === 'TilePaint' && !tilemapOpen)}
```

Assert the shipped bundle contains `Viewport tools`, `Translate`, `Scale`, `Tile Paint`, and `ViewportModeChanged`.

- [x] **Step 2: Run the tests to observe RED**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter "FullyQualifiedName~EditorShellToolsBarTests"
```

Expected: FAIL because the shell has no mode state or bar. Save to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-4-red-evidence.log`.

- [x] **Step 3: Implement the bar**

- Add `viewportMode` state, normalized from `ViewportModeChanged` to one of the four valid modes.
- Derive `tilemapOpen` from `tools.some(tool => tool.id === 'tilemap' && tool.isOpen)`.
- Add a second `.filebar-row` inside `.filebar` with `role="toolbar" aria-label="Viewport tools"` and four buttons using existing active-button styling and `aria-pressed`.
- Disable all mode buttons when `simulationMode === 'Playing'`; disable `Tile Paint` unless `tilemapOpen`.
- Change `.app-shell` grid row height from `44px` to `76px`; keep the native viewport slot and ownership untouched.
- Rebuild with:

```powershell
cd Engine.Frontend/frontend
npm.cmd run build
```

- [x] **Step 4: Run the tests to observe GREEN**

Run the Step 2 command and then full `Engine.Frontend.Tests`. Expected: all PASS. Save to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-4-green-evidence.log`.

- [x] **Step 5: Record evidence (do not commit)**

Write `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-4-report.md`. Verify HEAD and staged index remain invariant.

---

### Task 5: Selection overlays and draggable gizmos

**Files:**
- Modify: `Editor.Backend/Viewport/EditorViewportFrame.cs:11-16`
- Modify: `Editor.Backend/Scenes/EditorSceneSession.cs:585-624`
- Create: `Engine.Frontend/Shell/ViewportToolModeState.cs`
- Create: `Engine.Frontend/Shell/ViewportToolModeBridge.cs`
- Modify: `Engine.Frontend/Program.cs:28-30`, `:47-80`, `:106-146`
- Modify: `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:13-79`
- Create: `Engine.Frontend/Viewport/ViewportGizmoInputSnapshot.cs`
- Create: `Engine.Frontend/Viewport/ViewportGizmoTarget.cs`
- Create: `Engine.Frontend/Viewport/ViewportGizmoController.cs`
- Create: `Engine.Frontend/Viewport/ViewportGizmoEditRequest.cs`
- Modify: `Engine.Frontend/Viewport/FrontendGame.cs:24-57`, `:99-188`
- Test: `Engine.Frontend.Tests/FrontendViewportRendererTests.cs`
- Test: `Engine.Frontend.Tests/ViewportGizmoControllerTests.cs`
- Test: `Engine.Frontend.Tests/ViewportGizmoWiringTests.cs`

**Interfaces:**
- Consumes: `ViewportModeDto`; `ViewportToolModes`; transform command ids and payloads from Task 1; `Camera2D.ScreenToWorld/WorldToScreen` from `Engine/Utilities/Camera2D.cs:37-48`; real `GraphicsDevice.Viewport`.
- Produces:
  - `EditorViewportFrame(..., string? SelectedId, string GizmoMode)`.
  - `ViewportToolModeState.Mode -> string` and `Update(ViewportModeDto)`.
  - `ViewportGizmoTarget(float X, float Y, float Width, float Height, float ScaleX, float ScaleY)`.
  - `ViewportGizmoInputSnapshot(bool LeftDown, Vector2 Mouse, Vector2 PreviousMouse, Camera2D Camera, Viewport Viewport, ViewportGizmoTarget Target, string Mode, bool Enabled)`.
  - `ViewportGizmoController.Update(ViewportGizmoInputSnapshot input) -> ViewportGizmoEditRequest?`; `IsDragging -> bool`; `ShouldSuppressEditorInput -> bool`.
  - `ViewportGizmoEditRequest(string CommandId, string EntityId, float X, float Y)`.
  - `FrontendViewportRenderer.Render(GameScene scene, SessionGlobals session, EditorViewportFrame frame)`; `OverlayDrawsLastFrame -> int` for test observability.

- [x] **Step 1: Write the failing tests**

Add tests with these exact assertions:

```csharp
[Fact]
public void TranslateDragEmitsAbsoluteWorldPosition()
{
    // target at (4, 8), drag center handle by (10, 20) world pixels
    Assert.Equal("transform.translate", request.CommandId);
    Assert.Equal(14f, request.X);
    Assert.Equal(28f, request.Y);
}

[Fact]
public void ScaleAxisRoundsDeltaDividedByTenAndClampsMinimumToOne()
{
    // initial scale 4, drag right by 22 world pixels
    Assert.Equal("transform.scale", request.CommandId);
    Assert.Equal(6f, request.X);
    Assert.Equal(4f, request.Y);
}

[Fact]
public void SizeDividesDeltaByScale()
{
    // initial size 16x16, scale 4, drag right by 32 world pixels
    Assert.Equal("transform.size", request.CommandId);
    Assert.Equal(24f, request.X);
}

[Fact]
public void DragSuppressesPaintAndCamera()
{
    // arrange: left press hits a handle, then right-drag same frame
    Assert.True(controller.IsDragging);
    Assert.True(controller.ShouldSuppressEditorInput);
    Assert.Contains("ShouldSuppressEditorInput", FrontendGameSource);
}

[Fact]
public void NoSelectionOrPlayingDrawsNoOverlay()
{
    renderer.Render(scene, session, frame with SelectedId = null);
    Assert.Equal(0, renderer.OverlayDrawsLastFrame);
}
```

- [x] **Step 2: Run the tests to observe RED**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter "FullyQualifiedName~FrontendViewportRendererTests|FullyQualifiedName~ViewportGizmoControllerTests|FullyQualifiedName~ViewportGizmoWiringTests"
```

Expected: FAIL with missing types/frame members and no overlay draws. Save to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-5-red-evidence.log`.

- [x] **Step 3: Implement frame, bridge, renderer, and controller**

- Extend `EditorViewportFrame` with `SelectedId` and `GizmoMode`; populate both inside the existing `_frameLock` snapshot in `TryGetViewportFrame`.
- Add `ViewportToolModeState`/`ViewportToolModeBridge` and wire `Program` to publish `ViewportModeChanged` into the shared state used by `FrontendGame` and the renderer.
- Change `FrontendViewportRenderer.Render` to accept `EditorViewportFrame` in addition to scene/session. Resolve the selected entity by GUID, read `TransformComponent`, compute bounds from `RenderTopLeft` and `Size * Scale`, and draw a selection rectangle/pivot plus mode handles using `FillRect` inside the existing camera-transformed `SpriteBatch` block. Increment `OverlayDrawsLastFrame` for each overlay primitive. Skip overlays while playing, in `TilePaint`, or with no valid target.
- Implement `ViewportGizmoController` using `Camera2D.ScreenToWorld`, the WinForms handle taxonomy, and exact math from `Editor/MGWindow/Services/EditorInputService.cs:499-553`. Emit one request per completed drag step; clear drag state on release, mode change, play entry, or missing target.
- Wire `FrontendGame` so gizmo input is processed before paint input, paint is suppressed while dragging, and camera pan is skipped while dragging. Keep placement/shutdown checks, `frame.Host.Update` callback order, fixed ticks, and `base.Update` unchanged. Dispatch `ViewportGizmoEditRequest` through `host.Dispatcher` in `Program`.

- [x] **Step 4: Run the tests to observe GREEN**

Run the Step 2 command, then full `Engine.Frontend.Tests`. Expected: all PASS. Save to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-5-green-evidence.log`.

- [x] **Step 5: Record evidence (do not commit)**

Write `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-5-report.md`. Verify HEAD and staged index remain invariant.

---

### Task 6: Documentation sync and final verification

**Files:**
- Modify: `docs/00-status-and-scope.md`
- Modify: `docs/08-react-editor-boundary.md`
- Modify: `docs/10-known-issues.md`
- Modify: `docs/12-future-roadmap.md`
- Modify: `docs/14-alpha-todo.md`
- Modify: `docs/superpowers/specs/2026-11-29-viewport-gizmos-and-tools-bar-design.md`
- Modify: `docs/superpowers/plans/2026-11-29-viewport-gizmos-and-tools-bar.md`
- Create/Modify: `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/progress.md`
- Create/Modify: `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/final-verification.log`
- Test: `Engine.Frontend.Tests/DocumentationSyncTests.cs`

**Interfaces:**
- Consumes: all previous task reports and evidence logs.
- Produces: final docs with exact `path:line` citations, honest `Working`/`Partial` badges, complete ledger, and six-command verification evidence.

- [x] **Step 1: Write the failing documentation tests**

Add source-contract assertions for:

```text
spec status contains "Approved · Implemented"
every plan task checkbox is "[x]"
docs no longer claim viewport gizmos/tools are absent
docs state Play saves the canonical scene and Stop reloads it
docs state tile paint is gated on mode + open Tilemap tool + toggle
```

- [x] **Step 2: Run the checks to observe RED**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter "FullyQualifiedName~DocumentationSyncTests"
```

Expected: FAIL until docs are synced. Save to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-6-red-evidence.log`.

- [x] **Step 3: Sync docs and ledger**

Update status tables, capability lists, known issues, alpha todo, spec status, plan checkboxes, and the SDD ledger. Preserve historical test counts as historical; current totals must match the final build. Cite exact `path:line` anchors and do not present A12 as accepted.

- [x] **Step 4: Run all mandated verification commands**

Run and record each command with labels, output, and exit codes in `final-verification.log`:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/build.ps1
git -c core.safecrlf=false diff --check
powershell -ExecutionPolicy Bypass -File C:\Users\Gary\AppData\Local\Temp\opencode\check-markdown-links.ps1 -Root D:\GameDevelopment\Tesseract2D
& 'D:\GameDevelopment\Tesseract2D\.opencode\skills\impeccable\scripts\impeccable.cmd' detect --json --changed
git rev-parse HEAD
git diff --cached --name-only
```

Expected: build GREEN with zero errors and current suite totals; diff check clean; Markdown link check PASS; Impeccable exit 2 with only the two known pre-existing findings and no new Blocker/High/Medium; HEAD unchanged; staged index empty. Save to `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-6-green-evidence.log`.

- [x] **Step 5: Record evidence (do not commit)**

Write `.superpowers/sdd/2026-11-29-viewport-gizmos-and-tools-bar/task-6-report.md`. Verify HEAD and staged index remain invariant. Do not commit.

---

## Final handoff

After Task 6, report only with fresh observed evidence: final build/test counts, diff check, Markdown link check, Impeccable result, HEAD, staged index, and the SDD ledger path. Keep the A12 saved-project/pixel smoke explicitly open as a manual acceptance gate.
