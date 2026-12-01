# Preferences Tool Window and Viewport Camera Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make Preferences a usable native Photino tool window and add frontend-only right-drag/WASD/Arrow viewport camera panning.

**Architecture:** Preferences moves from a DOM modal to the existing built-in tool-window lifecycle, so it is a separate top-level native window instead of competing with the viewport HWND. Camera panning is handled by an injectable frontend controller called from `GameHost.Update`'s before-scene callback; the live renderer and UI hit-testing switch to `SessionGlobals.EditorCamera` and the real viewport size.

**Tech Stack:** .NET 8, MonoGame DesktopGL, Photino.NET, React/Vite, xUnit, Yaml/JSON tool manifests.

**Spec:** `docs/superpowers/specs/2026-11-29-preferences-tool-window-and-viewport-camera-design.md`

## Global Constraints

- DesktopGL and 2D only; Alpha v1.
- Use failing test → observed RED → minimal implementation → observed GREEN for every behavior change.
- No commits, staging, pushes, pulls, resets, cleans, merges, PRs, or worktrees. HEAD remains `6ba8da0702bb4733784483ae5142592486ac34be`; staged count remains `0`.
- Rebuild frontend only with `npm.cmd run build`; never hand-edit `Engine.Frontend/wwwroot/index.html`.
- Generated `theme.css`, `EditorTheme.cs`, `frontend/dist/`, and `wwwroot/index.html` are build outputs.
- No new command catalog id; catalog remains 59 ids. The only new stable id is built-in tool id `preferences`.
- No scene/entity DTO fields, project manifest schema changes, WinForms changes, `GISM/`, `MockGame`, `.mgcb`, `BuildContent.targets`, or content output path changes.
- Preserve update order `GameHost.Update` → input → scene managers → callback/fixed ticks → systems and render order tilemaps → systems → world UI → screen UI.
- Preserve `finally { End(); }` SpriteBatch lifetimes, tile-paint input, no-scene fallback, live render order, camera batching, SDL/Win32 ownership, and shutdown polling.
- No new engine→editor coupling. `Engine/` source must not change in this plan.

## Review Focus

- Closing the native Preferences window with unsaved draft colors must not alter shell/native theme state; task 2 keeps live preview local and relies only on `SettingsChanged` after save.
- Rapid close/reopen of Preferences must not close a newer generation; task 1 keeps `preferences` in existing `ToolSession`/`ToolWindowManager` generation handling and task 2 omits an in-body stale `tools.close` button.
- Keyboard panning must depend on native viewport focus; task 3 documents the MonoGame input adapter and task 4 source-contract test pins `Mouse.GetState()`/`Keyboard.GetState()` to `FrontendGame`.
- Play mode transition during a drag must not jump the camera; task 3 adds `PlayModeSkipsPanningButKeepsPreviousMouse`.
- Diagonal pan and zoom-normalized drag must not accelerate at low zoom; task 3 adds `RightDragDividesScreenDeltaByZoom`, `WasdPanIsNormalizedAndZoomScaled`, and `ArrowKeysPanWithoutRightButton`.

---

### Task 1: Register the Preferences built-in tool

**Files:**
- Modify: `Editor.Backend/Tools/BuiltInToolIds.cs`
- Create: `Engine.Frontend/tools/builtins/preferences/tool.json`
- Create: `Engine.Frontend/tools/builtins/preferences/README.md`
- Modify: `Engine.Frontend.Tests/ProjectToolRemovalTests.cs`
- Modify: `Engine.Frontend.Tests/BuiltInToolManifestTests.cs`
- Test: `Engine.Frontend.Tests/PreferencesToolManifestTests.cs`

**Interfaces:**
- Consumes: `ToolManifestLoader.LoadFile(string)` and `BuiltInToolIds.All`.
- Produces: `BuiltInToolIds.Preferences == "preferences"`; manifest id `preferences` with `surface: "react"`, `defaultVisible: false`, settings permissions/commands/events, and positive minimum size. Catalog command count stays 59.

- [x] **Step 1: Write the failing manifest/source test**

Create `Engine.Frontend.Tests/PreferencesToolManifestTests.cs`:

```csharp
using Editor.Backend.Tools;

namespace Engine.Frontend.Tests;

public sealed class PreferencesToolManifestTests
{
    [Fact]
    public void PreferencesIsABuiltInToolId()
    {
        Assert.Equal("preferences", BuiltInToolIds.Preferences);
        Assert.Contains(BuiltInToolIds.Preferences, BuiltInToolIds.All);
    }

    [Fact]
    public void PreferencesManifestUsesExistingSettingsCommands()
    {
        var path = Path.Combine(RepositoryRoot,
            "Engine.Frontend", "tools", "builtins", "preferences", "tool.json");
        var manifest = ToolManifestLoader.LoadFile(path);

        Assert.Equal("preferences", manifest.Id);
        Assert.Equal("Preferences", manifest.Title);
        Assert.Equal("react", manifest.Surface);
        Assert.False(manifest.DefaultVisible);
        Assert.Contains("settings:read", manifest.Permissions);
        Assert.Contains("settings:manage", manifest.Permissions);
        Assert.Contains("settings.load", manifest.Commands);
        Assert.Contains("settings.save", manifest.Commands);
        Assert.Contains("SettingsChanged", manifest.Events);
        Assert.True(manifest.MinWidth > 0);
        Assert.True(manifest.MinHeight > 0);
    }
}
```

Add a private `RepositoryRoot` property in this test class using the same upward search for `Tesseract2D.sln` as `Engine.Frontend.Tests/BuiltInToolManifestTests.cs`.

Also change `ProjectToolRemovalTests.BuiltInToolIdsHaveSevenIdsAndNoProjectId` so its name becomes `BuiltInToolIdsHaveEightIdsAndNoProjectId` and its assertion becomes `Assert.Equal(8, BuiltInToolIds.All.Count);`.

Add `preferences` to `BuiltInToolManifestTests.BuiltInIds` and its `BuiltInManifestLoadsWithValidApiVersion` theory so the full built-in manifest suite accounts for the new directory. Without this, `ProjectLocalManifestOverridesBuiltInById` still expects seven manifests while `ToolManifestLoader.LoadDirectory` finds eight.

- [x] **Step 2: Run the tests to verify RED**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter "FullyQualifiedName~PreferencesToolManifestTests|FullyQualifiedName~ProjectToolRemovalTests"
```

Expected: FAIL with `CS0117` for `BuiltInToolIds.Preferences`, missing `preferences/tool.json`, and `Assert.Equal() Failure Expected: 8 Actual: 7`.

- [x] **Step 3: Implement the built-in id and manifest**

In `Editor.Backend/Tools/BuiltInToolIds.cs`, add:

```csharp
public const string Preferences = "preferences";
```

and include `Preferences` in `All`.

Create `Engine.Frontend/tools/builtins/preferences/tool.json`:

```json
{
  "id": "preferences",
  "title": "Preferences",
  "apiVersion": 1,
  "surface": "react",
  "dock": "right",
  "permissions": ["settings:read", "settings:manage"],
  "commands": ["settings.load", "settings.save"],
  "events": ["SettingsChanged"],
  "menu": "Window/Preferences",
  "defaultVisible": false,
  "defaultGeometry": { "x": 240, "y": 160, "width": 760, "height": 640 },
  "minWidth": 640,
  "minHeight": 520
}
```

Create a short README following the style of `Engine.Frontend/tools/builtins/console/README.md` that states Preferences is a shell-owned settings tool reusing `settings.load`/`settings.save` and has no custom command.

- [x] **Step 4: Run the tests to verify GREEN**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter "FullyQualifiedName~PreferencesToolManifestTests|FullyQualifiedName~ProjectToolRemovalTests"
```

Expected: PASS with both new tests and the updated count test green.

- [x] **Step 5: Verify the command catalog did not grow**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter FullyQualifiedName~EditorBackendHostTests
```

Expected: PASS with `RegisteredCommandIds.Count == 59` unchanged. No commit or stage.

---

### Task 2: Convert Preferences into a React tool body

**Files:**
- Create: `Engine.Frontend/frontend/src/components/PreferencesTool.jsx`
- Delete: `Engine.Frontend/frontend/src/components/PreferencesModal.jsx`
- Modify: `Engine.Frontend/frontend/src/components/ToolHost.jsx:1-20`
- Modify: `Engine.Frontend/frontend/src/components/EditorShell.jsx:15-25`, `:101`, `:192-199`
- Modify: `Engine.Frontend/frontend/src/styles.css:2540-2565`
- Test: `Engine.Frontend.Tests/PreferencesBundleTests.cs`

**Interfaces:**
- Consumes: `settings.load`, `settings.save`, `SettingsChanged`, `theme.js` helpers, and `openTool(id)` from task 1.
- Produces: `ToolHost` maps `preferences` to a full-page tool body; `EditorShell` no longer mounts a modal; save still reloads the full DTO before patching `themeColors`.

- [x] **Step 1: Write the failing bundle/source tests**

Add to `Engine.Frontend.Tests/PreferencesBundleTests.cs`:

```csharp
[Fact]
public void ShellOpensPreferencesAsNativeTool()
{
    var shell = ReadFrontendSource("components/EditorShell.jsx");

    Assert.Contains("openTool('preferences')", shell, StringComparison.Ordinal);
    Assert.DoesNotContain("PreferencesModal", shell, StringComparison.Ordinal);
    Assert.DoesNotContain("preferencesOpen", shell, StringComparison.Ordinal);
}

[Fact]
public void ToolHostMapsPreferencesToReactBody()
{
    var host = ReadFrontendSource("components/ToolHost.jsx");

    Assert.Contains("import PreferencesTool", host, StringComparison.Ordinal);
    Assert.Contains("preferences: PreferencesTool", host, StringComparison.Ordinal);
}

[Fact]
public void PreferencesIsAFullPageToolNotAModal()
{
    var tool = ReadFrontendSource("components/PreferencesTool.jsx");

    Assert.Contains("preferences-tool", tool, StringComparison.Ordinal);
    Assert.DoesNotContain("aria-modal", tool, StringComparison.Ordinal);
    Assert.DoesNotContain("preferences-backdrop", tool, StringComparison.Ordinal);
}
```

Update the existing bundle assertions that look for `preferences-modal` so they look for `preferences-tool` and the stable `preferences-open` marker in `wwwroot/index.html`. The minifier does not preserve the local `openTool` identifier, so the exact `openTool('preferences')` click path is pinned by the source-level `ShellOpensPreferencesAsNativeTool` test instead.

- [x] **Step 2: Run the tests to verify RED**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter FullyQualifiedName~PreferencesBundleTests
```

Expected: FAIL because `PreferencesTool.jsx` does not exist and `EditorShell.jsx` still uses modal state.

- [x] **Step 3: Implement the tool body and shell wiring**

Create `PreferencesTool.jsx` by moving the color rows, draft/persistent refs, `settings.load` on mount, `SettingsChanged` subscription, `updateToken`, `resetToken`, and fresh-full-DTO `save()` logic from `PreferencesModal.jsx`. Remove the fixed backdrop, dialog role, Escape handler, Cancel/Close buttons, and `onClose`; use a `<section className="preferences-tool">` root. Save leaves the native window open.

Modify `ToolHost.jsx` to import `PreferencesTool` and add `preferences: PreferencesTool` to `REAL_TOOL_BODIES`.

Modify `EditorShell.jsx` to remove `preferencesOpen`, `closePreferences`, the `PreferencesModal` import, and its mount; change the header button to `onClick={() => openTool('preferences')}`. Keep the `data-testid="preferences-open"` attribute and shell theme application unchanged.

Modify `styles.css` so the old `.preferences-backdrop` rule becomes `.preferences-tool` with full-height scrollable tool content; keep `.preferences-modal` row/action rules if they are still used by the new body, otherwise rename them consistently.

- [x] **Step 4: Rebuild the shipped bundle**

Run:

```powershell
npm.cmd run build
```

from `Engine.Frontend/frontend`.

Expected: Vite build succeeds and writes `frontend/dist/` plus `Engine.Frontend/wwwroot/index.html`. Do not hand-edit output files.

- [x] **Step 5: Run the tests to verify GREEN**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter "FullyQualifiedName~PreferencesBundleTests|FullyQualifiedName~EditorBackendHostTests"
```

Expected: PASS, including 59 unchanged command ids and shipped-bundle assertions.

- [x] **Step 6: Verify no stale modal reference remains**

Run:

```powershell
rg "PreferencesModal|preferences-backdrop|preferencesOpen" Engine.Frontend/frontend/src Engine.Frontend/wwwroot/index.html
```

Expected: no matches. No commit or stage.

---

### Task 3: Add the frontend camera controller

**Files:**
- Create: `Engine.Frontend/Viewport/IViewportCameraInput.cs`
- Create: `Engine.Frontend/Viewport/ViewportCameraInputSnapshot.cs`
- Create: `Engine.Frontend/Viewport/MonoGameViewportCameraInput.cs`
- Create: `Engine.Frontend/Viewport/ViewportCameraController.cs`
- Test: `Engine.Frontend.Tests/ViewportCameraControllerTests.cs`

**Interfaces:**
- Consumes: `Camera2D.Position` and `Camera2D.Zoom` from `Engine/Utilities/Camera2D.cs:11-47`.
- Produces: `ViewportCameraController.Update(Camera2D camera, float deltaTime, bool playModeActive)`; `MonoGameViewportCameraInput.Read()` returns `ViewportCameraInputSnapshot`.

- [x] **Step 1: Write the failing controller tests**

Create tests with a private fake input returning a supplied snapshot:

```csharp
private sealed class FakeInput(ViewportCameraInputSnapshot snapshot) : IViewportCameraInput
{
    public int ReadCount { get; private set; }

    public ViewportCameraInputSnapshot Read()
    {
        ReadCount++;
        return snapshot;
    }
}
```

```csharp
[Fact]
public void RightDragDividesScreenDeltaByZoom()
{
    var camera = new Camera2D { Position = new Vector2(100, 100), Zoom = 2f };
    var input = new FakeInput(new(
        RightButtonDown: true,
        MousePosition: new Point(120, 140),
        PreviousMousePosition: new Point(100, 100),
        W: false, A: false, S: false, D: false,
        Up: false, Down: false, Left: false, ArrowRight: false));
    var controller = new ViewportCameraController(input);

    controller.Update(camera, 1f / 60f, playModeActive: false);

    Assert.Equal(new Vector2(90, 80), camera.Position);
}

[Fact]
public void WasdPanIsNormalizedAndZoomScaled()
{
    var camera = new Camera2D { Zoom = 2f };
    var input = new FakeInput(new(
        RightButtonDown: false,
        MousePosition: Point.Zero,
        PreviousMousePosition: Point.Zero,
        W: true, A: true, S: false, D: false,
        Up: false, Down: false, Left: false, ArrowRight: false));
    var controller = new ViewportCameraController(input);

    controller.Update(camera, 0.5f, playModeActive: false);

    var expected = Vector2.Normalize(new Vector2(-1, -1)) * (600f / 2f) * 0.5f;
    Assert.Equal(expected.X, camera.Position.X, 4);
    Assert.Equal(expected.Y, camera.Position.Y, 4);
}

[Fact]
public void ArrowKeysPanWithoutRightButton()
{
    var camera = new Camera2D { Zoom = 1f };
    var input = new FakeInput(new(
        RightButtonDown: false,
        MousePosition: Point.Zero,
        PreviousMousePosition: Point.Zero,
        W: false, A: false, S: false, D: false,
        Up: false, Down: false, Left: true, ArrowRight: false));
    var controller = new ViewportCameraController(input);

    controller.Update(camera, 0.1f, playModeActive: false);

    Assert.True(camera.Position.X < 0f);
}

[Fact]
public void PlayModeSkipsPanningButKeepsPreviousMouse()
{
    var camera = new Camera2D { Position = Vector2.Zero, Zoom = 1f };
    var input = new FakeInput(new(
        RightButtonDown: true,
        MousePosition: new Point(50, 60),
        PreviousMousePosition: new Point(10, 20),
        W: true, A: false, S: false, D: false,
        Up: false, Down: false, Left: false, ArrowRight: false));
    var controller = new ViewportCameraController(input);

    controller.Update(camera, 0.25f, playModeActive: true);

    Assert.Equal(Vector2.Zero, camera.Position);
    Assert.Equal(1, input.ReadCount);
}
```

Use a local `Normalized()` helper or `Vector2.Normalize`; use xUnit precision overloads for float assertions.

- [x] **Step 2: Run the tests to verify RED**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter FullyQualifiedName~ViewportCameraControllerTests
```

Expected: FAIL with `CS0246` for the controller, input interface, and snapshot.

- [x] **Step 3: Implement the input seam and controller**

`ViewportCameraInputSnapshot` is a sealed record with the exact named members used by the tests.

`IViewportCameraInput` declares `ViewportCameraInputSnapshot Read()`.

`MonoGameViewportCameraInput` stores the previous `MouseState`, reads `Mouse.GetState()` and `Keyboard.GetState()`, maps W/A/S/D and arrows to the snapshot booleans, and records the current mouse state as the next previous state. It updates the stored previous mouse even when the caller later skips panning.

`ViewportCameraController` stores the input and exposes `Update(Camera2D camera, float deltaTime, bool playModeActive)`. In play mode it calls `input.Read()` and returns without mutating the camera. Otherwise it:

1. Applies right-drag delta as `camera.Position -= new Vector2(current.X - previous.X, current.Y - previous.Y) / Math.Max(camera.Zoom, 0.01f)`.
2. Builds keyboard pan axes from W/S/A/D and arrow booleans, normalizes when nonzero, and adds `pan * (600f / Math.Max(camera.Zoom, 0.01f)) * deltaTime`.

- [x] **Step 4: Run the tests to verify GREEN**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter FullyQualifiedName~ViewportCameraControllerTests
```

Expected: PASS with four controller tests. No commit or stage.

---

### Task 4: Wire the controller into the live viewport

**Files:**
- Modify: `Engine.Frontend/Viewport/FrontendGame.cs:32-53`, `:79-86`, `:141-148`
- Modify: `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:44-50`, `:86-96`
- Modify: `Engine.Frontend/Shell/EditorShellController.cs:225-244`
- Modify: `Engine.Frontend.Tests/SimulationViewportTests.cs:77-92`
- Test: `Engine.Frontend.Tests/LiveViewportContractTests.cs`

**Interfaces:**
- Consumes: `ViewportCameraController.Update`, `MonoGameViewportCameraInput`, `SessionGlobals.EditorCamera`, `SessionGlobals.SetViewport`, and `UIInputSystem.SetViewport`.
- Produces: live editor camera panning; renderer and UI hit-testing share `session.EditorCamera` and `GraphicsDevice.Viewport`.

- [x] **Step 1: Write the failing source-contract tests**

Add to `Engine.Frontend.Tests/LiveViewportContractTests.cs`:

```csharp
[Fact]
public void FrontendGameUpdatesCameraControllerInsideHostCallback()
{
    var source = RepoSource("Engine.Frontend", "Viewport", "FrontendGame.cs");
    var callback = source.IndexOf("frame.Host.Update(deltaTime, () =>", StringComparison.Ordinal);
    Assert.True(callback >= 0);

    var body = source[callback..];
    Assert.Contains("_cameraController.Update(", body, StringComparison.Ordinal);
    Assert.Contains("_simulationState.PlayModeActive", body, StringComparison.Ordinal);
    Assert.Contains("frame.Session.SetViewport(GraphicsDevice.Viewport)", body, StringComparison.Ordinal);
    Assert.Contains("GetSystem<UIInputSystem>()?.SetViewport(GraphicsDevice.Viewport)", body, StringComparison.Ordinal);
}

[Fact]
public void RendererUsesSessionEditorCamera()
{
    var source = RepoSource("Engine.Frontend", "Viewport", "FrontendViewportRenderer.cs");

    Assert.Contains("session.EditorCamera.GetViewMatrix(_graphicsDevice.Viewport)", source, StringComparison.Ordinal);
    Assert.Contains("var camera = session.EditorCamera;", source, StringComparison.Ordinal);
    Assert.DoesNotContain("_simulationState.EditorCamera", source, StringComparison.Ordinal);
}
```

Remove the obsolete `ViewportSimulationState.EditorCamera` assertions from `SimulationViewportTests.cs:77-92`; keep the `ActiveGameCamera` snapshot/mode assertions.

- [x] **Step 2: Run the tests to verify RED**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter "FullyQualifiedName~LiveViewportContractTests|FullyQualifiedName~SimulationViewportTests"
```

Expected: FAIL because `FrontendGame` has no camera controller and the renderer still reads `_simulationState.EditorCamera`.

- [x] **Step 3: Implement live wiring**

Add `using Engine.Core.ECS.Systems;` and an optional constructor parameter `IViewportCameraInput? cameraInput = null` to `FrontendGame`. Initialize `_cameraController = new ViewportCameraController(cameraInput ?? new MonoGameViewportCameraInput());`.

Inside the existing `frame.Host.Update(deltaTime, () => { ... })` callback, before the fixed-tick loop:

```csharp
frame.Session.SetViewport(GraphicsDevice.Viewport);
frame.Scene?.Systems.GetSystem<UIInputSystem>()?.SetViewport(GraphicsDevice.Viewport);
_cameraController.Update(frame.Session.EditorCamera, deltaTime, _simulationState.PlayModeActive);
```

Keep the fixed-tick loop and `_host` snapshot unchanged.

In `FrontendViewportRenderer.Render`, replace `_simulationState.EditorCamera` with `session.EditorCamera` in the view matrix. Change `DrawEditorGridAndAxes()` to `DrawEditorGridAndAxes(SessionGlobals session)`, call it as `DrawEditorGridAndAxes(session)` from `Render`, and use `session.EditorCamera` inside it. Do not change the render order or either `finally { End(); }` block.

Remove `ViewportSimulationState.EditorCamera` and update `SimulationViewportTests` accordingly.

- [x] **Step 4: Run focused and regression tests to verify GREEN**

Run:

```powershell
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter "FullyQualifiedName~LiveViewportContractTests|FullyQualifiedName~SimulationViewportTests|FullyQualifiedName~ViewportCameraControllerTests|FullyQualifiedName~ViewportTilePaintRouterTests|FullyQualifiedName~BackendBridgeTests"
```

Expected: PASS, with tile-paint and bridge behavior unchanged. No commit or stage.

---

### Task 5: Documentation sync and final verification

**Files:**
- Modify: `docs/00-status-and-scope.md`
- Modify: `docs/08-react-editor-boundary.md`
- Modify: `docs/10-known-issues.md`
- Modify: `docs/12-future-roadmap.md`
- Modify: `docs/14-alpha-todo.md`
- Modify: `docs/superpowers/specs/2026-11-29-preferences-tool-window-and-viewport-camera-design.md`
- Create: `.superpowers/sdd/2026-11-29-preferences-tool-window-and-viewport-camera/progress.md`

**Interfaces:**
- Consumes: verified RED/GREEN evidence from tasks 1–4.
- Produces: source-anchored docs, honest status badges, final verification log, unchanged HEAD/staged state.

- [x] **Step 1: Record RED/GREEN evidence in the SDD ledger**

Create the progress ledger with one section per task, exact commands, observed RED output, observed GREEN output, files changed, and final verification results. Mark all tasks complete only after the commands are observed.

- [x] **Step 2: Sync docs with exact anchors**

Update docs so they state:

- Preferences is a `Working` native tool window, not a shell DOM modal; no new command id.
- Camera panning is frontend-only with right-drag and WASD/Arrows; zoom and gizmos remain open.
- The live renderer and UI hit-testing use `SessionGlobals.EditorCamera` and the real viewport.
- Current test totals from the final build, with links to the new spec/plan/ledger.

Use exact `path:line` citations after the code is final. Do not present gizmos, zoom, or engine input extensions as implemented.

- [x] **Step 3: Mark spec and plan complete**

Set the spec status to `Approved · Implemented`. Check every plan task checkbox and add a final verification section with observed outputs.

- [x] **Step 4: Run final verification**

Run these commands and capture outputs:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/build.ps1
git -c core.safecrlf=false diff --check
powershell -ExecutionPolicy Bypass -File C:\Users\Gary\AppData\Local\Temp\opencode\check-markdown-links.ps1 -Root D:\GameDevelopment\Tesseract2D
& 'D:\GameDevelopment\Tesseract2D\.opencode\skills\impeccable\scripts\impeccable.cmd' detect --json --changed
git rev-parse HEAD
git diff --cached --name-only
```

Expected: build GREEN with zero errors; all three suites GREEN; diff check clean; Markdown link check PASS; Impeccable only known pre-existing findings; HEAD `6ba8da0702bb4733784483ae5142592486ac34be`; staged list empty. No commit or stage.

### Final verification

Observed outputs from running the mandated commands:

- **Build**: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1` — GREEN; zero errors; all three test suites GREEN (Engine.Tests 112/112, Engine.Frontend.Tests 264/264, Editor.Backend.Tests 276/276)
- **Diff check**: `git -c core.safecrlf=false diff --check` — clean; no whitespace errors
- **Markdown links**: `powershell -ExecutionPolicy Bypass -File C:\Users\Gary\AppData\Local\Temp\opencode\check-markdown-links.ps1 -Root D:\GameDevelopment\Tesseract2D` — PASS
- **Impeccable**: `& 'D:\GameDevelopment\Tesseract2D\.opencode\skills\impeccable\scripts\impeccable.cmd' detect --json --changed` — exit 2 (detector's "findings present" code); output contains exactly the two known pre-existing findings; no new Blockers/High/Medium
- **HEAD**: `git rev-parse HEAD` — `6ba8da0702bb4733784483ae5142592486ac34be` unchanged
- **Staged index**: `git diff --cached --name-only` — empty; no staged changes

All plan task checkboxes are complete. HEAD remains `6ba8da0702bb4733784483ae5142592486ac34be`; staged index is empty. Links: [spec](../specs/2026-11-29-preferences-tool-window-and-viewport-camera-design.md), [ledger](../../../.superpowers/sdd/2026-11-29-preferences-tool-window-and-viewport-camera/progress.md).
