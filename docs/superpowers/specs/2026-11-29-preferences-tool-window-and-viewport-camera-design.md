# Frontend Preferences tool window and viewport camera panning

**Status:** Approved · Implemented · **Owner:** Tesseract2D Alpha v1 · **Scope:** DesktopGL, 2D only, Photino/React shell and native MonoGame viewport

## Problem

Two Alpha v1 viewport issues were reported after the theme-preferences work:

1. The Preferences dialog is unusable because it is a DOM overlay inside WebView2 (`Engine.Frontend/frontend/src/components/PreferencesModal.jsx:145-155`, `Engine.Frontend/frontend/src/styles.css:2540-2548`) while the native viewport is a separate borderless SDL/DesktopGL HWND placed over the reserved DOM slot (`Engine.Frontend/Viewport/FrontendGame.cs:55-77`, `Engine.Frontend/Interop/Win32Window.cs:29-60`). `z-index` only orders WebView2 DOM content; it cannot cover a separate native window. The native viewport's only hide/show path is minimize/close (`Engine.Frontend/Viewport/ViewportWindowCoordinator.cs:46-60`, `:87-94`), and no code reacts to Preferences opening.

2. The frontend viewport cannot be panned. `FrontendGame.HandlePaintInput()` reads only left-button state (`Engine.Frontend/Viewport/FrontendGame.cs:161-180`). The renderer draws from `ViewportSimulationState.EditorCamera` (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:44-50`, `:86-96`), while `UIInputSystem` receives `SessionGlobals.EditorCamera` and `SessionGlobals.Viewport` (`Engine/ECS/Managers/SystemsManager.cs:86-90`), which the frontend never synchronizes to the real viewport. The WinForms editor has working camera input in `Editor/MGWindow/Services/EditorInputService.cs:208-271`, but none of it is shared with the frontend.

## Decisions

- Preferences becomes a **native Photino tool window** using the existing tool lifecycle. It is not a DOM modal in the shell.
- Camera panning is **frontend-only**. No `Engine/` source, `IInputSource`, `InputManager`, scene DTO, or project manifest schema changes.
- Controls are **right-button drag to pan** plus **WASD/Arrow keys whenever the viewport has native focus**. Play mode disables editor panning. No zoom in this change.
- The native session camera becomes the rendering source of truth for the editor viewport, so renderer and UI hit-testing use the same camera and viewport.

## Design

### 1. Preferences as a built-in tool window

Add a stable built-in tool id `preferences` (`Editor.Backend/Tools/BuiltInToolIds.cs:7-24`) and an on-disk manifest at `Engine.Frontend/tools/builtins/preferences/tool.json`. The manifest declares:

- `id: "preferences"`, `title: "Preferences"`, `surface: "react"`, `defaultVisible: false`.
- Permissions `settings:read` and `settings:manage`.
- Commands `settings.load` and `settings.save`; event `SettingsChanged`.
- A practical default geometry and native minimum size, matching the existing manifest fields (`Editor.Backend/Tools/ToolManifestDto.cs:38-49`).

No command is added: the catalog remains at 59 ids (`Engine.Frontend/Host/EditorBackendHost.cs:83-105`, `Engine.Frontend.Tests/EditorBackendHostTests.cs:108`). The tool count changes from seven to eight, so the source-contract test at `Engine.Frontend.Tests/ProjectToolRemovalTests.cs:32-36` is updated deliberately.

`EditorShell` replaces local `preferencesOpen` state with `openTool('preferences')` through the existing `tools.open` path (`Engine.Frontend/frontend/src/components/EditorShell.jsx:101`, `:194-196`). The shell keeps applying saved overrides on startup and `SettingsChanged` (`Engine.Frontend/frontend/src/components/EditorShell.jsx:33-65`), so the native viewport and shell stay themed even while the Preferences window is closed.

`ToolHost` maps `preferences` to a full-page React tool body (`Engine.Frontend/frontend/src/components/ToolHost.jsx:12-20`, `:87-115`). `PreferencesModal.jsx` is replaced by `PreferencesTool.jsx`: the color rows, validation, live CSS preview, reset, and fresh-full-DTO save from `Engine.Frontend/frontend/src/theme.js` and the old modal remain, but the fixed backdrop, `aria-modal` dialog wrapper, and in-body Cancel/Close actions are removed. The native window title bar owns close; save leaves the tool window open. This avoids a stale-generation `tools.close` race in the tool lifecycle (`Editor.Backend/Tools/ToolSession.cs:89-123`, `:165-191`).

`SettingsChanged` events already broadcast to the shell and all tool windows through `WindowBroadcaster` (`Engine.Frontend/Shell/WindowBroadcaster.cs:14-31`) and `ToolWindowManager.Broadcast` (`Engine.Frontend/Shell/ToolWindowManager.cs:179-201`), so other webviews refresh without custom messaging. Because Preferences is now a real top-level Photino window created by `PhotinoToolWindowFactory` (`Engine.Frontend/Shell/PhotinoToolWindowFactory.cs:19-59`) and presented by `ToolWindowManager` (`:203-291`), it no longer participates in the native viewport HWND's stacking order.

### 2. Frontend camera controller

Add `ViewportCameraController` in `Engine.Frontend/Viewport/`. It is a pure class that mutates an injected `Camera2D` from an injected input snapshot and delta time:

- `RightDown`, current/previous mouse position, and held keys are supplied by a small `IViewportCameraInput` seam. A MonoGame adapter reads `Mouse.GetState()` and `Keyboard.GetState()`; tests supply a fake snapshot. This mirrors the existing injectable-controller pattern used for tile paint (`Engine.Frontend/Viewport/ViewportTilePaintController.cs:40-76`).
- Right-drag delta is converted with `screenDelta / Zoom` so the dragged world point stays under the cursor (`Engine/Utilities/Camera2D.cs:24-47`).
- WASD/Arrow input is normalized and applied at `600f / Zoom` units per second, matching the WinForms pan speed policy (`Editor/MGWindow/Services/EditorInputService.cs:245-251`).
- The controller records mouse position even when panning is disabled, avoiding a jump when re-entering editor mode.
- No right-button-held requirement for WASD; this is the explicit user choice and differs from WinForms parity.

`FrontendGame` constructs one controller and updates it inside the existing `GameHost.Update` before-scene callback (`Engine/Runtime/GameHost.cs:290-314`, `Engine.Frontend/Viewport/FrontendGame.cs:141-148`). That preserves the required order: `Session.UpdateInput()` → managers → callback/camera/fixed ticks → systems. The controller receives `_simulationState.PlayModeActive` on every update (`Engine.Frontend/Viewport/FrontendGame.cs:145-149`) and skips mutation while play mode is active (`Engine.Frontend/Viewport/ViewportCameraController.cs:21-27`).

In the same callback, the frontend synchronizes the real backbuffer viewport:

- `frame.Session.SetViewport(GraphicsDevice.Viewport)`.
- `frame.Scene.Systems.GetSystem<UIInputSystem>()?.SetViewport(GraphicsDevice.Viewport)`, because `UIInputSystem` copies the viewport at construction (`Engine/ECS/Systems/UIInputSystem.cs:30-45`) and the backend session starts with the default 1×1 viewport (`Engine/Runtime/SessionGlobals.cs:19-37`).

`FrontendViewportRenderer.Render` uses `session.EditorCamera` for the view matrix and editor grid instead of `_simulationState.EditorCamera` (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:44-50`, `:86-96`). The now-unused `ViewportSimulationState.EditorCamera` property and its test (`Engine.Frontend.Tests/SimulationViewportTests.cs:77-92`) are removed; `ActiveGameCamera` remains for play/editor separation. Render order, `finally { End(); }` lifetimes, tilemap-first rendering, and screen/world UI batches stay unchanged (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:51-80`).

### 3. Tests and generated output

RED→GREEN coverage will include:

- Built-in tool id/manifest/source-contract tests for `preferences`, including tool count and absence of new command ids.
- Bundle/source tests that the shell opens `preferences` through `tools.open`, `ToolHost` maps it, and the shipped bundle contains the tool body and no shell modal mount.
- `ViewportCameraController` tests for right-drag direction, zoom-normalized drag, WASD/Arrow normalization, play-mode gating, and no jump after a disabled frame.
- Source-contract tests that `FrontendGame` calls the controller in the `GameHost.Update` callback, that `FrontendViewportRenderer` reads `session.EditorCamera`, and that the real viewport is pushed into `SessionGlobals`/`UIInputSystem`.
- Existing live-viewport, paint, tool-window generation, settings, and theme tests must remain GREEN.

All frontend changes are rebuilt only with `npm.cmd run build`; generated `theme.css`, `EditorTheme.cs`, `frontend/dist/`, and `wwwroot/index.html` are regenerated by that command and never hand-edited.

## Non-goals

- No selection-driven gizmos or translate/scale/size tool window.
- No camera zoom, F-focus, or engine input abstraction changes.
- No WinForms changes, `GISM/`, `MockGame`, `.mgcb`, content output path, scene/entity DTO fields, or project manifest schema changes.
- No new command catalog id. The only new stable id is the built-in tool id `preferences`.
- No commit, stage, push, pull, reset, clean, merge, PR, or worktree operation.

## Acceptance criteria

- Clicking Preferences activates a separate native Photino window that renders above the viewport and is usable.
- Save updates shell and native viewport colors through `SettingsChanged`; closing the window does not revert unsaved preview colors.
- Right-drag pans the viewport; WASD and Arrow keys pan when the viewport has focus; Play mode stops editor panning.
- UI hit-testing and live rendering use the same camera and the real viewport size.
- Full verification: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`, `git -c core.safecrlf=false diff --check`, Markdown link check, and Impeccable changed-code detector. HEAD and staged state remain unchanged.

## Final verification

Observed outputs from running the mandated commands:

- **Build**: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1` — GREEN; zero errors; all three test suites GREEN (Engine.Tests 112/112, Engine.Frontend.Tests 264/264, Editor.Backend.Tests 276/276)
- **Diff check**: `git -c core.safecrlf=false diff --check` — clean; no whitespace errors
- **Markdown links**: `powershell -ExecutionPolicy Bypass -File C:\Users\Gary\AppData\Local\Temp\opencode\check-markdown-links.ps1 -Root D:\GameDevelopment\Tesseract2D` — PASS
- **Impeccable**: `& 'D:\GameDevelopment\Tesseract2D\.opencode\skills\impeccable\scripts\impeccable.cmd' detect --json --changed` — exit 2 (detector's "findings present" code); output contains exactly the two known pre-existing findings; no new Blockers/High/Medium
- **HEAD**: `git rev-parse HEAD` — `6ba8da0702bb4733784483ae5142592486ac34be` unchanged
- **Staged index**: `git diff --cached --name-only` — empty; no staged changes

All code changes are finalized; HEAD remains `6ba8da0702bb4733784483ae5142592486ac34be`; staged index is empty. Links: [plan](../plans/2026-11-29-preferences-tool-window-and-viewport-camera.md), [ledger](../../../.superpowers/sdd/2026-11-29-preferences-tool-window-and-viewport-camera/progress.md).
