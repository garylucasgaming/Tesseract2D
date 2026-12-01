# 2026-11-29 — Live engine viewport and content-builder hookup

**Status:** Proposed · **Owner:** Tesseract2D Alpha v1 · **Scope:** DesktopGL, 2D only, new Photino/React host

## 1. Problem

The Photino/React editor owns a real MonoGame `Game` on a dedicated viewport thread (`Engine.Frontend/Program.cs:48-68`), but that game only draws generated placeholder geometry (`Engine.Frontend/Viewport/FrontendGame.cs:128-159`). The backend already loads and mutates a live `GameScene` headlessly (`Editor.Backend/Scenes/EditorSceneSession.cs:736-763`), and the WinForms viewport already demonstrates the exact engine frame order to preserve (`Editor/MGWindowControl.cs:80-129`, `:135-176`).

Separately, WinForms auto-runs `DynamicBuilder` on project load, passing the opened project folder through engine context paths (`Editor/Form1.cs:327-368`, `:399-431`). The React host has no equivalent build trigger; `Engine.Frontend` and `Editor.Backend` do not reference `Engine.Content` (`Engine.Frontend/Engine.Frontend.csproj:17-19`, `Editor.Backend/Editor.Backend.csproj:10-12`).

This design closes both gaps without touching frozen WinForms code, `.mgcb`, `BuildContent.targets`, `MockGame`, scene DTOs, or the manifest schema.

## 2. Decision

**`FrontendGame` keeps driving the MonoGame loop.** It calls `GameHost.Update`, `GameHost.TickUpdate`, and `GameHost.Render` itself from its existing `Update`/`Draw` overrides. The backend contributes only a lazy frame source that resolves the active engine host, session, play state, and content root each frame, plus a renderer bridge that forwards `GameHost.Render` into `FrontendGame`'s `SpriteBatch`/`ContentManager`.

The content builder becomes a backend service triggered after a successful project open. It mirrors the WinForms `ContentBuilderParams` exactly and uses `ProjectInfoDto.RootPath` rather than the WinForms static bridge.

This is deliberately not a backend-owned frame pump. A separate `Update()` driver on the backend would add indirection without benefit: `FrontendGame` is already the `Game`, and the authoritative frame loop should remain there.

## 3. Why not just build a second `GameHost` in `FrontendGame`

`EditorSceneSession` owns the active host and replaces it on scene activation, simulation stop, and project reload (`Editor.Backend/Scenes/EditorSceneSession.cs:719-734`). Backend commands mutate that host's scene in place. A viewport-local host would either mutate a stale scene or create two hosts updating the same objects. The lazy frame source avoids both problems while leaving frame execution in the frontend.

## 4. Frame order to preserve

### 4.1 Update

WinForms computes elapsed time, reattaches the active scene if the reference changed, publishes `PlayState`, updates editor input context, clamps delta time, then calls `GameHost.Update` with an editor callback (`Editor/MGWindowControl.cs:80-117`). Inside that callback it updates editor input and runs fixed ticks while `PlayState` is true (`Editor/MGWindowControl.cs:100-117`). `GameHost.Update` itself runs `Initialize`, `Session.UpdateInput`, scene-manager init/update, the caller callback, then `scene.Update` (`Engine/Runtime/GameHost.cs:295-314`). DesktopGL uses the same `GameHost.Update` + fixed-tick callback shape (`Engine.Desktop/Game1.cs:112-129`).

The frontend will follow that same order:

1. Apply pending viewport placement and shutdown checks (`Engine.Frontend/Viewport/FrontendGame.cs:80-105`).
2. Sample tile-paint input as today (`Engine.Frontend/Viewport/FrontendGame.cs:112-126`).
3. Resolve the current backend frame. If no project/scene is open, keep the existing placeholder path.
4. Set `host.Context.PlayState` from the backend's authoritative simulation mode.
5. Clamp delta time to `0.25f` and call `host.Update(deltaTime, callback)`.
6. In the callback, accumulate fixed ticks and call `host.TickUpdate(1f / 60f)` while playing; reset the accumulator when not playing.
7. Call `base.Update(gameTime)`.

No system order changes are permitted. `SystemsManager` already skips non-editor systems during update/tick and deliberately does not skip them during render (`Engine/ECS/Managers/SystemsManager.cs:158-223`, `:250-254`).

### 4.2 Render

WinForms calls `GameHost.Render()` (`Editor/MGWindowControl.cs:120-129`), which iterates active scenes and calls `IFrameRenderer.Render(scene, session)` (`Engine/Runtime/GameHost.cs:322-326`; `Engine/Runtime/IFrameRenderer.cs:9-16`). The WinForms renderer then clears, begins a camera-transformed `SpriteBatch`, draws tilemaps, systems, world UI, screen UI, and editor overlays in that order (`Editor/MGWindowControl.cs:135-176`).

The frontend renderer bridge will preserve that order, excluding WinForms-only selection/gizmo state:

1. Clear to the existing editor theme canvas color.
2. Begin `SpriteBatch` with `ViewportSimulationState.EditorCamera.GetViewMatrix(GraphicsDevice.Viewport)`.
3. Draw editor grid/axes while not playing.
4. `scene.Render(spriteBatch, Content)` for tilemaps (`Engine/ECS/GameScene.cs:279-282`).
5. `scene.Systems.Render(spriteBatch, Content)`.
6. `scene.Systems.RenderUI(..., UISpace.World)`.
7. While not playing, `scene.Systems.RenderUI(..., UISpace.Screen)`.
8. End the camera batch.
9. While playing, begin a separate `PointClamp` batch and render `UISpace.Screen` UI, matching WinForms (`Editor/MGWindowControl.cs:172-176`).

The static mode strip, selection box, corner brackets, and telemetry bars are removed from the live path. They remain only as the fallback when no scene is available, so a bare launcher viewport does not regress to a blank window.

## 5. Proposed components

### 5.1 `EditorBackendViewportFrameSource` (Editor.Backend)

A narrow adapter over `EditorSceneSession` exposes:

- `bool TryGetFrame(out EditorViewportFrame frame)`, where the frame carries the current `GameHost`, `SessionGlobals`, `GameScene`, play-state flag, and resolved content root.
- `void SetViewportRenderer(Action<GameScene, SessionGlobals> handler)` for the renderer bridge.

It is a resolver, not a frame pump. Every viewport frame calls `TryGetFrame`, so host swaps after `scene.activate` or `simulation.stop` are picked up automatically. Access to the mutable session fields is guarded so the viewport thread sees a consistent host/mode/root tuple.

`EditorSceneSession` gains internal accessors for this adapter and changes `_host` construction to use one long-lived renderer bridge instance rather than `NullFrameRenderer` (`Editor.Backend/Scenes/EditorSceneSession.cs:751-752`). The bridge's `Shutdown()` stays a no-op because `GameHost.Shutdown` is called on every committed host replacement (`Editor.Backend/Scenes/EditorSceneSession.cs:733`).

### 5.2 `EditorViewportFrameRenderer` (Editor.Backend)

An `IFrameRenderer` implementation with a replaceable render handler:

- `Initialize` is a no-op.
- `Render(scene, session)` invokes the registered handler, if any.
- `Shutdown` is a no-op so it survives host replacement.

This keeps `GameHost.Render()` unchanged and gives tests a simple seam: register a handler and assert that `host.Render()` forwards the live scene.

### 5.3 `FrontendGame` changes (Engine.Frontend)

`FrontendGame` receives the frame source instead of raw placeholder-only state. It keeps:

- native SDL/Win32 placement and ownership behavior (`Engine.Frontend/Viewport/FrontendGame.cs:43-95`);
- shutdown polling (`:97-101`);
- tile-paint input gating (`:112-126`).

It adds:

- lazy frame resolution in `Update`/`Draw`;
- `GameHost.Update` + fixed-tick callback in `Update`;
- `GameHost.Render` in `Draw`;
- a `RenderScene` callback implementing the order in §4.2;
- content root resolution to `Path.Combine(contentRoot, "Bin", "Content")`, mirroring WinForms (`Editor/Form1.cs:335-336`).

The existing `ViewportSimulationState` remains the source for editor camera and overlay mode, but the backend simulation mode remains authoritative for `GameHost` play state.

### 5.4 Input source

Backend hosts are currently built with `NullInputSource` (`Editor.Backend/Scenes/EditorSceneSession.cs:751`). For live viewport frames, the host must use `MonoGameInputSource`, as DesktopGL does (`Engine.Desktop/Game1.cs:79`). To keep headless backend tests deterministic, `EditorSceneSession` and `EditorBackendHost` gain optional factory injection; the production frontend supplies `MonoGameInputSource`, while tests keep `NullInputSource`.

### 5.5 `EditorContentBuildService` (Editor.Backend)

Add an `Engine.Content` project reference to `Editor.Backend`, then implement a background service that mirrors `Form1.RunContentBuilder()` (`Editor/Form1.cs:399-431`):

```text
WorkingDirectory = ProjectLayout.GetAssetsPath(root, manifest)
SourceDirectory  = ProjectLayout.GetAssetsPath(root, manifest)
OutputDirectory  = Path.Combine(ProjectLayout.GetContentPath(root, manifest), "Bin")
Platform         = TargetPlatform.DesktopGL
Mode             = ContentBuilderMode.Builder
```

`ProjectLayout.GetContentPath` and `GetAssetsPath` are manifest-aware (`Engine/Runtime/ProjectLayout.cs:52-68`). `DynamicBuilder.GetContentCollection` already supplies wildcard/copy rules (`Engine.Content/Builder/DynamicBuilder.cs:29-55`); this design does not add `.mgcb` bookkeeping.

`EditorBackendHost.HandleProjectOpened` calls the service after `SceneSession.OpenProject(project)` succeeds (`Engine.Frontend/Host/EditorBackendHost.cs:160-199`). Repeated opens are already filtered by the host's distinct-project logic. Build start, completion, and failure are logged through `EngineContentLogger`/`Log`, preserving the WinForms console behavior without adding a new command id or React UI.

`MockGame` stays untouched: it remains the external dev-branch content-builder sentinel (`Engine/Utilities/MockGame.cs:26-45`).

## 6. Boundaries and non-goals

- No engine→editor coupling is added. `Editor.Backend` depends on `Engine.Core` and `Engine.Content`; the frontend depends on `Editor.Backend`. Engine code does not learn about Photino, React, or WinForms.
- No WinForms files change.
- No scene/entity DTO, manifest schema, command catalog, `.mgcb`, `BuildContent.targets`, or content output path changes.
- No gameplay behavior is added. Systems are reused as registered; system execution order remains registration order.
- Gizmos, selection-driven overlays, and editor camera manipulation are not part of this change. The existing editor camera is only used as the view matrix.
- `content.build` as a public command with job/status events remains a future API decision. This change implements the automatic host-side trigger only.

## 7. TDD plan

Tests are written first and observed RED before implementation.

1. **Editor.Backend frame source tests**
   - no frame before project open;
   - frame exposes the active host/scene/play state after project open;
   - a changed host is visible after `scene.activate`/`simulation.stop`;
   - renderer bridge forwards to the registered handler and survives `Shutdown`.

2. **Editor.Backend content-build tests**
   - argument derivation uses manifest-aware assets/content roots and `DesktopGL`;
   - no `.mgcb`, `BuildContent.targets`, or `MockGame` references are introduced;
   - `EditorBackendHost` calls an injectable build service only after a successful project open;
   - failures are logged and do not break shell notification.

3. **Engine.Frontend source-contract tests**
   - `FrontendGame` calls `host.Update`, `host.TickUpdate`, and `host.Render`;
   - live render order contains tilemaps → systems → world UI → screen UI;
   - placeholder-only draws are confined to the no-scene fallback;
   - content root uses `Bin/Content`.

No React source changes are expected, so `npm.cmd run build` is only run if that changes.

## 8. Verification

- `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`
- `git -c core.safecrlf=false diff --check`
- Markdown link check over changed docs
- Impeccable changed-code detector
- Confirm HEAD remains `6ba8da0702bb4733784483ae5142592486ac34be` and staged count remains `0`

Docs to update after implementation: `docs/00-status-and-scope.md`, `docs/08-react-editor-boundary.md`, `docs/09-build-and-content.md`, `docs/12-future-roadmap.md`, `docs/14-alpha-todo.md`, and `Engine.Frontend/README.md`, each with exact `path:line` citations and honest status badges.
