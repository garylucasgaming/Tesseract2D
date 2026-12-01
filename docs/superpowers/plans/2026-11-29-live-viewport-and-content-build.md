# Live Viewport and Content Builder Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the Photino/MonoGame viewport render the active engine scene through `GameHost` in the WinForms order, and auto-run the MonoGame content builder from the opened project root.

**Architecture:** `FrontendGame` remains the MonoGame loop owner. A backend frame source resolves the current `GameHost`/`SessionGlobals`/`GameScene`/play state each frame, and a long-lived `IFrameRenderer` bridge forwards `GameHost.Render` into a frontend renderer that uses the existing `SpriteBatch`/`ContentManager`. A backend content-build service mirrors `Form1.RunContentBuilder()` using `ProjectInfoDto.RootPath`.

**Tech Stack:** .NET 8, C#, xUnit, MonoGame DesktopGL, Photino.NET, React bundle, YamlDotNet, MonoGame Content Pipeline.

**Spec:** `docs/superpowers/specs/2026-11-29-live-viewport-and-content-build-design.md`

## Global Constraints

- HEAD must remain `6ba8da0702bb4733784483ae5142592486ac34be`; staged count must remain `0`. **Do not commit, stage, push, pull, reset, clean, merge, PR, or create worktrees.**
- Every behavior change follows failing test → observed RED → minimal implementation → observed GREEN. Record commands and outcomes in `.superpowers/sdd/2026-11-29-live-viewport-and-content-build/progress.md`.
- Rebuild React only with `npm.cmd run build`; never hand-edit `Engine.Frontend/wwwroot/index.html`.
- Preserve `GameHost.Update` order: `Initialize`, `Session.UpdateInput`, scene-manager init/update, callback, `scene.Update` (`Engine/Runtime/GameHost.cs:295-314`). Preserve `GameHost.Render` order (`Engine/Runtime/GameHost.cs:322-326`) and the WinForms render sequence (`Editor/MGWindowControl.cs:135-176`).
- Do not add scene/entity DTO fields, manifest schema fields, command catalog ids, or WinForms features.
- Do not touch `GISM/`, `MockGame`, `.mgcb`, `BuildContent.targets`, or content output path conventions.
- Do not worsen engine→editor coupling. Engine code must not learn about Photino, React, WinForms, or editor services.
- Alpha v1, DesktopGL, 2D only. No gameplay behavior, gizmos, or selection overlays are added.
- Full verification after implementation: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`, `git -c core.safecrlf=false diff --check`, Markdown link check, Impeccable changed-code detector.

## Review Focus

- **No project/scene open:** viewport must keep the current placeholder path and must not throw. Test: Task 3 `NoFrameKeepsPlaceholderPathWithoutThrowing`.
- **Host replacement after `scene.activate`/`simulation.stop`:** viewport must resolve the new host each frame; renderer bridge must survive the old host's `Shutdown`. Tests: Task 2 `ReturnsReplacementHostAfterCommit` and `RendererSurvivesHostShutdown`; Task 3 `ResolvesFrameEveryUpdateAndDraw`.
- **Play-mode gating:** non-`UsedInEditor` systems stay out of update/tick, but render previews still run; screen-space UI uses a separate `PointClamp` batch while playing. Tests: Task 3 `LiveRenderOrderMatchesWinFormsSequence` and `FixedTicksOnlyWhilePlaying`.
- **Content path correctness:** builder args use assets root and `Content/Bin`; viewport `Content.RootDirectory` uses `Bin/Content`; no `.mgcb` edits. Tests: Task 4 `BuildArgumentsMirrorWinForms` and `BuildArgumentsDoNotTouchMgcb`; Task 3 `UsesBinContentRoot`.
- **Build failure / repeated project open:** a failed build must not break shell opening; repeated opens must not start overlapping builds. Tests: Task 4 `FailedBuildDoesNotBlockShellNotification` and `SecondOpenReusesInFlightBuild`.

---

## File Structure

- Create `.superpowers/sdd/2026-11-29-live-viewport-and-content-build/progress.md` — TDD evidence ledger.
- Create `Editor.Backend/Viewport/EditorViewportFrame.cs` — immutable frame snapshot type.
- Create `Editor.Backend/Viewport/EditorViewportFrameRenderer.cs` — long-lived `IFrameRenderer` bridge.
- Create `Editor.Backend/Viewport/EditorViewportFrameSource.cs` — lazy resolver over `EditorSceneSession`.
- Modify `Editor.Backend/Scenes/EditorSceneSession.cs` — expose frame accessors, use the bridge renderer, optional input-source factory.
- Create `Editor.Backend/Content/EditorContentBuildService.cs` — builder argument derivation and background build.
- Modify `Editor.Backend/Editor.Backend.csproj` — add `Engine.Content` reference.
- Modify `Engine.Frontend/Host/EditorBackendHost.cs` — expose frame source, trigger injectable content build on project open.
- Create `Engine.Frontend/Viewport/FrontendViewportRenderer.cs` — live scene draw order.
- Modify `Engine.Frontend/Viewport/FrontendGame.cs` — frame-driven update/draw with placeholder fallback.
- Modify `Engine.Frontend/Program.cs` — install live input factory and frame source.
- Create tests in `Editor.Backend.Tests/` and `Engine.Frontend.Tests/`.
- Update docs listed in the spec §8 after GREEN.

---

### Task 1: TDD ledger and renderer bridge

**Files:**
- Create: `.superpowers/sdd/2026-11-29-live-viewport-and-content-build/progress.md`
- Create: `Editor.Backend/Viewport/EditorViewportFrameRenderer.cs`
- Test: `Editor.Backend.Tests/ViewportRendererBridgeTests.cs`

**Interfaces:**
- Consumes: `Engine.Core.Runtime.IFrameRenderer`, `Engine.Core.ECS.GameScene`, `Engine.Core.Runtime.SessionGlobals`.
- Produces: `Editor.Backend.Viewport.EditorViewportFrameRenderer` with `SetHandler(Action<GameScene, SessionGlobals>? handler)`, `Render(GameScene, SessionGlobals)`, and no-op `Initialize`/`Shutdown`.

- [ ] **Step 1: Create the ledger with the approved spec/plan links and initial blank RED/GREEN table**

Use columns: task, test, command, result, evidence. Do not record results until commands have been run.

- [ ] **Step 2: Write the failing renderer bridge test**

```csharp
[Fact]
public void RenderForwardsSceneAndSessionToRegisteredHandler()
{
    var renderer = new EditorViewportFrameRenderer();
    var scene = CreateScene();
    var session = CreateSession();
    GameScene? seenScene = null;
    SessionGlobals? seenSession = null;

    renderer.SetHandler((s, context) => { seenScene = s; seenSession = context; });
    renderer.Render(scene, session);

    Assert.Same(scene, seenScene);
    Assert.Same(session, seenSession);
}

[Fact]
public void RendererSurvivesHostShutdown()
{
    var renderer = new EditorViewportFrameRenderer();
    var scene = CreateScene();
    var session = CreateSession();
    var calls = 0;

    renderer.SetHandler((_, _) => calls++);
    renderer.Shutdown();
    renderer.Render(scene, session);

    Assert.Equal(1, calls);
}
```

Use existing test helpers or construct minimal `GameScene`/`SessionGlobals` instances; do not load scene files.

- [ ] **Step 3: Run the test to verify RED**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --filter FullyQualifiedName~ViewportRendererBridgeTests`
Expected: FAIL because `EditorViewportFrameRenderer` does not exist.

Record the command/output in the ledger.

- [ ] **Step 4: Implement `EditorViewportFrameRenderer`**

Implement the exact interface above. `Render` uses `Volatile.Read` for the handler. `Initialize` and `Shutdown` are intentionally empty so host replacement does not clear the frontend handler.

- [ ] **Step 5: Run the test to verify GREEN**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --filter FullyQualifiedName~ViewportRendererBridgeTests`
Expected: PASS. Record the result in the ledger.

---

### Task 2: Lazy frame source over `EditorSceneSession`

**Files:**
- Create: `Editor.Backend/Viewport/EditorViewportFrame.cs`
- Create: `Editor.Backend/Viewport/EditorViewportFrameSource.cs`
- Modify: `Editor.Backend/Scenes/EditorSceneSession.cs:26`, `:736-763`
- Test: `Editor.Backend.Tests/ViewportFrameSourceTests.cs`

**Interfaces:**
- Consumes: `Editor.Backend.Viewport.EditorViewportFrameRenderer` from Task 1; `EditorSceneSession.RequireProjectRootPath()` (`Editor.Backend/Scenes/EditorSceneSession.cs:545-548`).
- Produces: `EditorViewportFrame(GameHost Host, SessionGlobals Session, GameScene Scene, bool PlayModeActive, string ContentRoot)`; `IEditorViewportFrameSource.TryGetFrame(out EditorViewportFrame frame)`; `IEditorViewportFrameSource.SetRenderer(Action<GameScene, SessionGlobals> handler)`; `EditorBackendHost.ViewportFrames` property of type `IEditorViewportFrameSource`.

- [ ] **Step 1: Write the failing frame-source tests**

```csharp
[Fact]
public void NoFrameBeforeProjectOpen()
{
    var session = CreateSession();
    var source = new EditorViewportFrameSource(session);

    Assert.False(source.TryGetFrame(out _));
}

[Fact]
public void FrameExposesActiveHostSceneAndPlayState()
{
    var session = CreateSessionWithOpenProject();
    var source = new EditorViewportFrameSource(session);

    Assert.True(source.TryGetFrame(out var frame));
    Assert.NotNull(frame.Host.Scene);
    Assert.Same(frame.Host.Scene, frame.Scene);
    Assert.Equal(frame.Host.Session, frame.Session);
    Assert.False(frame.PlayModeActive);
}

[Fact]
public void ReturnsReplacementHostAfterCommit()
{
    var session = CreateSessionWithOpenProject();
    var source = new EditorViewportFrameSource(session);
    Assert.True(source.TryGetFrame(out var first));

    session.Activate("Scenes/Second.scene");

    Assert.True(source.TryGetFrame(out var second));
    Assert.NotSame(first.Host, second.Host);
    Assert.Same(second.Host.Scene, second.Scene);
}
```

Add `session.Play()` assertions for `PlayModeActive == true`. Use a portable temp fixture under the test output directory; never modify the author's saved projects.

- [ ] **Step 2: Run the test to verify RED**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --filter FullyQualifiedName~ViewportFrameSourceTests`
Expected: FAIL because frame-source types do not exist. Record RED in the ledger.

- [ ] **Step 3: Define `EditorViewportFrame`**

Create the public record struct with exactly these members:

```csharp
public readonly record struct EditorViewportFrame(
    GameHost Host,
    SessionGlobals Session,
    GameScene Scene,
    bool PlayModeActive,
    string ContentRoot);
```

- [ ] **Step 4: Implement frame access in `EditorSceneSession`**

Add a private lock guarding `_host`, `_rootPath`, `_activeScenePath`, and `_simulationMode` reads/writes used by frames. Add internal methods:

```csharp
internal bool TryGetViewportFrame(out EditorViewportFrame frame)
internal void SetViewportRenderer(Action<GameScene, SessionGlobals> handler)
```

Set `PlayModeActive = _simulationMode == SimulationModes.Playing`. Resolve `ContentRoot` as `Path.Combine(ProjectLayout.GetContentPath(_rootPath, manifest), "Bin", "Content")`.

Store one `EditorViewportFrameRenderer` field and pass it to every `GameHost` created by `LoadHost`; leave `Shutdown()` no-op. Add an optional `Func<IInputSource>` constructor parameter defaulting to `NullInputSource` so production can supply `MonoGameInputSource` without changing headless tests.

- [ ] **Step 5: Implement `EditorViewportFrameSource`**

`TryGetFrame` calls the internal session accessor and returns the record unchanged. `SetRenderer` forwards to the long-lived renderer bridge. Add a public `ViewportFrames` property to `EditorBackendHost` backed by this source so `Program.cs` can inject it into `FrontendGame`.

- [ ] **Step 6: Run the test to verify GREEN**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --filter FullyQualifiedName~ViewportFrameSourceTests`
Expected: PASS. Record GREEN in the ledger.

---

### Task 3: Frontend-driven live viewport

**Files:**
- Create: `Engine.Frontend/Viewport/FrontendViewportRenderer.cs`
- Modify: `Engine.Frontend/Viewport/FrontendGame.cs:24-41`, `:67-159`
- Modify: `Engine.Frontend/Program.cs:23-24`, `:53-68`
- Test: `Engine.Frontend.Tests/LiveViewportContractTests.cs`

**Interfaces:**
- Consumes: `IEditorViewportFrameSource` from Task 2; `ViewportSimulationState`, `ViewportRenderState`, `ViewportWindowCoordinator`, `ViewportTilePaintController` as already used by `FrontendGame`.
- Produces: `FrontendViewportRenderer.Render(GameScene scene, SessionGlobals session)`; `FrontendGame` constructor gains `IEditorViewportFrameSource frameSource` as the second parameter; existing behavior is preserved when no frame exists.

- [ ] **Step 1: Write failing source-contract tests**

Create tests that read `Engine.Frontend/Viewport/FrontendGame.cs`, `Engine.Frontend/Viewport/FrontendViewportRenderer.cs`, and `Engine.Frontend/Program.cs` as linked test content. Assert:

- `NoFrameKeepsPlaceholderPathWithoutThrowing`: `FrontendGame.cs` contains `if (!_frameSource.TryGetFrame(out var frame))` before `frame.Host.Update` and still contains `DrawAmbientGlow`.
- `ResolvesFrameEveryUpdateAndDraw`: `_frameSource.TryGetFrame` occurs in both `Update` and `Draw`.
- `FixedTicksOnlyWhilePlaying`: source contains `_physicsAccumulator += deltaTime`, `if (frame.PlayModeActive)`, `_host.TickUpdate(TargetTickTime)`, and accumulator reset.
- `LiveRenderOrderMatchesWinFormsSequence`: renderer source contains, in order, `GetViewMatrix`, `scene.Render`, `scene.Systems.Render`, `UISpace.World`, `UISpace.Screen`, `PointClamp`, and a second `UISpace.Screen`.
- `UsesBinContentRoot`: renderer/frame source path contains `Path.Combine(..., "Bin", "Content")` and no `MGCB` edit.
- `UsesLiveInputSource`: `Program.cs` passes a `MonoGameInputSource` factory into `EditorBackendHost`.

- [ ] **Step 2: Run the tests to verify RED**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter FullyQualifiedName~LiveViewportContractTests`
Expected: FAIL because the new files/source strings do not exist. Record RED in the ledger.

- [ ] **Step 3: Implement `FrontendViewportRenderer`**

Constructor: `(GraphicsDevice graphicsDevice, SpriteBatch spriteBatch, ContentManager content, ViewportSimulationState simulationState)`.

`Render(GameScene scene, SessionGlobals session)`:

1. Clear to `EditorTheme.Canvas`.
2. Begin `SpriteBatch` with `simulationState.EditorCamera.GetViewMatrix(graphicsDevice.Viewport)`.
3. While editor mode, draw the existing grid/axes helpers.
4. Call `scene.Render(spriteBatch, content)`, `scene.Systems.Render(spriteBatch, content)`, and `scene.Systems.RenderUI(..., UISpace.World)`.
5. While editor mode, call `RenderUI(..., UISpace.Screen)` in the same batch, then `End()`.
6. While playing, begin a second batch with `SamplerState.PointClamp`, call `RenderUI(..., UISpace.Screen)`, then `End()`.

Do not include selection box, telemetry strip, or mode strip in the live path.

- [ ] **Step 4: Implement `FrontendGame` frame driving**

Add the frame-source constructor parameter. In `LoadContent`, create `FrontendViewportRenderer` and call `_frameSource.SetRenderer(_renderer.Render)`.

In `Update`, after placement/shutdown/paint handling:

```csharp
if (!_frameSource.TryGetFrame(out var frame))
{
    base.Update(gameTime);
    return;
}

frame.Host.Context.PlayState = frame.PlayModeActive;
var deltaTime = Math.Min((float)gameTime.ElapsedGameTime.TotalSeconds, 0.25f);
if (frame.PlayModeActive)
    _physicsAccumulator += deltaTime;
else
    _physicsAccumulator = 0f;

frame.Host.Update(deltaTime, () =>
{
    while (frame.PlayModeActive && _physicsAccumulator >= TargetTickTime)
    {
        frame.Host.TickUpdate(TargetTickTime);
        _physicsAccumulator -= TargetTickTime;
    }
});
```

`TargetTickTime` is `1f / 60f`. Keep `base.Update(gameTime)` after this block.

In `Draw`, resolve the frame; if none, run the existing placeholder draw method. If present, call `frame.Host.Render()` and then `base.Draw(gameTime)`. Do not call placeholder helpers on the live path.

- [ ] **Step 5: Wire production host in `Program.cs`**

Change `new EditorBackendHost()` to `new EditorBackendHost(() => new MonoGameInputSource())`. Pass `host.SceneSession`-backed `IEditorViewportFrameSource` into `new FrontendGame(...)` as the second argument, preserving all existing slot/coordinator/paint arguments.

- [ ] **Step 6: Run the tests to verify GREEN**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter FullyQualifiedName~LiveViewportContractTests`
Expected: PASS. Record GREEN in the ledger.

- [ ] **Step 7: Run the affected suites**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj` and `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj`
Expected: all tests pass. Record counts in the ledger.

---

### Task 4: Backend content-builder hookup

**Files:**
- Create: `Editor.Backend/Content/EditorContentBuildService.cs`
- Modify: `Editor.Backend/Editor.Backend.csproj:10-12`
- Modify: `Engine.Frontend/Host/EditorBackendHost.cs:49-94`, `:160-199`
- Test: `Editor.Backend.Tests/ContentBuildServiceTests.cs`
- Test: `Editor.Backend.Tests/EditorBackendHostContentBuildTests.cs`

**Interfaces:**
- Consumes: `Engine.Content.Builder.DynamicBuilder`, `Engine.Content.Builder.EngineContentLogger`, `ProjectLayout`, `Editor.Backend.Projects.ProjectInfoDto`.
- Produces: `IContentBuildService.BuildAsync(string projectRoot, CancellationToken cancellationToken = default)`; `EditorContentBuildService.BuildArguments(string projectRoot, ProjectManifest? manifest)` returns `ContentBuilderParams`; `EditorBackendHost` constructor becomes `EditorBackendHost(Func<IInputSource>? inputSourceFactory = null, IContentBuildService? contentBuildService = null)`.

- [ ] **Step 1: Write failing content-build tests**

```csharp
[Fact]
public void BuildArgumentsMirrorWinForms()
{
    var root = CreateTempProjectRoot(out var manifest);
    var args = EditorContentBuildService.BuildArguments(root, manifest);

    Assert.Equal(ContentBuilderMode.Builder, args.Mode);
    Assert.Equal(ProjectLayout.GetAssetsPath(root, manifest), args.WorkingDirectory);
    Assert.Equal(ProjectLayout.GetAssetsPath(root, manifest), args.SourceDirectory);
    Assert.Equal(Path.Combine(ProjectLayout.GetContentPath(root, manifest), "Bin"), args.OutputDirectory);
    Assert.Equal(TargetPlatform.DesktopGL, args.Platform);
}

[Fact]
public void BuildArgumentsDoNotTouchMgcb()
{
    var root = CreateTempProjectRoot(out var manifest);
    _ = EditorContentBuildService.BuildArguments(root, manifest);

    Assert.Empty(Directory.GetFiles(root, "*.mgcb", SearchOption.AllDirectories));
    Assert.Empty(Directory.GetFiles(root, "BuildContent.targets", SearchOption.AllDirectories));
}
```

Add `FailedBuildDoesNotBlockShellNotification` and `SecondOpenReusesInFlightBuild` using a fake `IContentBuildService` injected into `EditorBackendHost` and a project-open event payload. Assert that `EditorShellRequested` still fires when the fake build fails and that one `BuildAsync` call is observed for two identical opens.

- [ ] **Step 2: Run the tests to verify RED**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --filter "FullyQualifiedName~ContentBuildServiceTests|FullyQualifiedName~EditorBackendHostContentBuildTests"`
Expected: FAIL because the service and host parameter do not exist. Record RED in the ledger.

- [ ] **Step 3: Add the `Engine.Content` reference and implement the service**

Add `<ProjectReference Include="..\Engine.Content\Engine.Content.csproj" />` to `Editor.Backend/Editor.Backend.csproj`.

Implement `BuildArguments` exactly per the spec. `BuildAsync` loads the manifest with `ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(projectRoot))`, creates `DynamicBuilder`, assigns `EngineContentLogger`, and runs `builder.Run(BuildArguments(...))` on `Task.Run`. Swallow/log exceptions through `Log.Error` instead of throwing to the caller. Maintain one in-flight build per canonical project root.

Do not wire `MockGame`, edit `.mgcb`, or change intermediate/output directories.

- [ ] **Step 4: Trigger content build on project open**

In `EditorBackendHost.HandleProjectOpened`, after `SceneSession.OpenProject(project)` succeeds, call `_contentBuildService.BuildAsync(project.RootPath)`. If no service was injected, create/use the default service once. A build failure must not prevent `PublishHierarchyChanged()` or `NotifyShell(project)`.

- [ ] **Step 5: Run the tests to verify GREEN**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --filter "FullyQualifiedName~ContentBuildServiceTests|FullyQualifiedName~EditorBackendHostContentBuildTests"`
Expected: PASS. Record GREEN in the ledger.

---

### Task 5: Docs and full verification

**Files:**
- Modify: `docs/00-status-and-scope.md`, `docs/08-react-editor-boundary.md`, `docs/09-build-and-content.md`, `docs/12-future-roadmap.md`, `docs/14-alpha-todo.md`, `Engine.Frontend/README.md`
- Test: full verification commands below

**Interfaces:**
- Consumes: all GREEN tasks above.
- Produces: honest source-derived status claims with exact `path:line` citations.

- [ ] **Step 1: Update docs**

Change "native viewport draws placeholders" claims to "live scene rendering through backend frame source" only where source supports it. Keep A12 open if content-pipeline end-to-end acceptance still requires the author's saved-project smoke test. Add exact paths/lines for the frame source, renderer bridge, live renderer, content-build service, and host trigger.

- [ ] **Step 2: Run the full build script**

Run: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`
Expected: 8 projects build with 0 errors. Record output summary.

- [ ] **Step 3: Run all affected test suites**

Run: `dotnet test Engine.Tests/Engine.Tests.csproj`, `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj`, `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj`
Expected: all pass with no failures.

- [ ] **Step 4: Run hygiene checks**

Run: `git -c core.safecrlf=false diff --check`
Expected: no output.

Run the repository Markdown link check command used previously.
Expected: `broken=0`.

Run the Impeccable changed-code detector.
Expected: only the two known pre-existing findings (grid advisory and generated-bundle glow), or document any new finding and fix it.

- [ ] **Step 5: Confirm repository invariants**

Run: `git rev-parse HEAD; git diff --cached --name-only`
Expected: `6ba8da0702bb4733784483ae5142592486ac34be` and empty staged list.

Record final verification in the ledger.
