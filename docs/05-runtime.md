# Runtime

This document describes the runtime as it executes today. `GameScene` is the scene container, `GameHost` owns the shared frame loop and a host-local `SceneManager` registry, and both the WinForms editor viewport and the DesktopGL front end delegate common update/tick/render work to it. Disk loading stays in the host: `GameHost.LoadManifestScenes` calls `SceneSerializer.LoadScene`, registers named scenes, and activates the manifest startup scene. `SceneManager` no longer has serialized `LoadScene`/`PreLoadScene` methods. DesktopGL can boot from a project manifest, but runtime asset loading and visual confirmation remain open. See [01-architecture.md](01-architecture.md) for layering intent, [02-ecs.md](02-ecs.md) for systems and manager internals, and [12-future-roadmap.md §3.8](12-future-roadmap.md) for scene-switching scope.

**Status:** `Working` for context, session state, manifest config, shared host, additive scene registry, and ordered multi-scene frames; `Partial` for DesktopGL content/GUI verification; serialized loading on `SceneManager` is not implemented by design.

## Runtime services at a glance

| Service | Role | Status | Evidence |
| --- | --- | --- | --- |
| `GameScene` | Scene container: entities, systems, managers, physics, databases, maps, update/render entry points | Partial | `Engine/ECS/GameScene.cs:62-90`, `:105-134`, `:269-282` |
| `IEngineContext` / `EngineContext` | Injectable per-host project context, manifest, and path helpers with static compatibility bridge | Working | `Engine/Runtime/EngineContext.cs:13-43`, `:48-93` |
| `SessionGlobals` | Per-session input source, `InputManager`, loaded gameplay action map, editor camera, viewport | Working | `Engine/Runtime/SessionGlobals.cs:14-94` |
| `GameHost` | Shared frame loop, manifest scene loading, activation, reload, and ordered render dispatch | Working | `Engine/Runtime/GameHost.cs:44-65`, `:81-189`, `:191-288`, `:297-352` |
| `IFrameRenderer` / `IInputSource` | Platform presentation and input boundaries | Working | `Engine/Runtime/IFrameRenderer.cs:5-16`; `Engine/Runtime/IInputSource.cs` |
| `GameManager` | Per-scene service with `Initialize`/`Update`/`Shutdown` and inert `IsPersistent` | Partial | `Engine/Runtime/GameManager.cs:11-37`; `Engine/Runtime/SceneManager.cs:143-184` |
| `ManagersManager` | Duplicate-guarded registry and `GetManager<T>()` lookup | Working | `Engine/ECS/Managers/ManagersManager.cs:23-54` |
| `SceneManager` | Instance registry of named, load-ordered active scenes; no disk I/O | Working | `Engine/Runtime/SceneManager.cs:15-141`, `:186-192` |
| `Globals` | Static compatibility shim over the current `SessionGlobals` | Partial | `Engine/Runtime/Globals.cs:10-43`, `Engine/Runtime/SessionGlobals.cs:17` |
| `InputManager` | Mouse/keyboard/gamepad polling with one snapshot per frame, raw edge events, and named gameplay action queries/events | Working (host-driven) | `Engine/Runtime/InputManager.cs:8-187`, `Engine/Runtime/SessionGlobals.cs:45-56` |
| `AudioSystem` / `IAudioPlayback` | Per-scene gameplay audio: play-on-start, loop/volume/pitch, component `Play`/`Stop` events, editor previews, voice release on stop/dispose | Working | `Engine/ECS/Systems/AudioSystem.cs:24-269`, `Engine/Runtime/AudioPlayback.cs:12-93` |
| `Camera2D` | Position/zoom/rotation, view matrix, origin-aware screen↔world transforms | Working | `Engine/Utilities/Camera2D.cs:14-53` |
| `ViewportLayout` | Pure letterbox fit of a project's target resolution into a host rectangle | Working | `Engine/Runtime/ViewportLayout.cs:12-58` |
| `AssetManager` | Asset-type → subfolder mapping, content keys, physical paths | Partial | `Engine/Utilities/AssetManager.cs:57-123` |
| `ProjectPaths` | Canonical gameplay script source and compiler output paths | Working | `Engine/Runtime/ProjectPaths.cs:10-43` |
| `ProjectLayout` | Manifest-aware manifest/content/scene/script/database and gameplay-action path resolution with canonical fallbacks | Working | `Engine/Runtime/ProjectLayout.cs:16-108`, `:110-247` |
| `Log` | Severity-tagged diagnostic event bus | Working | `Engine/Utilities/Log.cs:9-65` |
| `GameWorldManager` | Global `TileSize` consumed by `Map` | Partial | `Engine/Runtime/GameWorldManager.cs:10-18`, `Engine/Gameplay/Map.cs:195-200` |
| `MockGame` / `MockGraphicsDeviceService` | Pure placeholder `Game` instance required by an experimental MonoGame hot content loader | Experimental | `Engine/Utilities/MockGame.cs:11-45`; sentinel comment at `:26-29` |

## Context and session state

`IEngineContext` owns project root/name/manifest, `PlayState`, `SelectedTileIndex`, `ActiveScene`, and path helpers (`Engine/Runtime/EngineContext.cs:13-43`). `EngineContext` is the mutable implementation: manifest-aware paths are computed by `ProjectLayout` with `ProjectPaths` as the script-output fallback (`:67-93`, `Engine/Runtime/ProjectLayout.cs:95-114`). It exposes a static `Current` compatibility bridge for code not yet injected (`:48-54`). Hosts should create one context per session; the frozen WinForms editor keeps its existing static API by delegating to that bridge and mounts the shared manifest reader (`Editor/Services/EditorContextManager.cs:10-17`, `:91-120`).

`SessionGlobals` owns `InputManager`, `EditorCamera`, `Viewport`, and the current `IInputSource`; its static `Current` is another compatibility shim (`Engine/Runtime/SessionGlobals.cs:14-94`). Built-in input systems are constructed from these injected session services rather than static globals (`Engine/ECS/Managers/SystemsManager.cs:64-68`, `:112-116`). `Globals.Current` can point at a session for older WinForms callers (`Engine/Runtime/Globals.cs:10-43`).

- **Input:** `SessionGlobals.UpdateInput()` loads the project action map when the project root changes, flushes held actions when `PlayState` flips, then calls `InputManager.Update()` (`Engine/Runtime/SessionGlobals.cs:45-93`). `InputManager.Update` captures one `InputSnapshot` (mouse position and left/right/middle buttons, absolute wheel value, keyboard, and player-one gamepad), keeps the previous snapshot for edge/delta reads, raises left down/up, mouse moved with delta, and key down/up/held events, and updates named gameplay actions (`Engine/Runtime/InputManager.cs:8-187`; `Engine/Runtime/IInputSource.cs:11-42`). Desktop uses `MonoGameInputSource` (`Engine/Runtime/MonoGameInputSource.cs:11-22`, `Engine.Desktop.Host/DesktopGame.cs:67`); headless hosts and tests can use `NullInputSource`. Hosts that already captured input pass `captureInput: false` to `GameHost.Update` so devices are not read twice (`Engine/Runtime/GameHost.cs:290-317`).
- **Gameplay actions:** the engine-owned map is versioned YAML at `<content-root>/GameplayInput.inputactions` (`ProjectLayout.GetInputActionsPath`, `Engine/Runtime/ProjectLayout.cs:89-99`); the editor's separate `Content/InputActions.json` is not read by this path. Each action OR-s a list of `Microsoft.Xna.Framework.Input.Keys` and gamepad `Buttons` (`Engine/Runtime/InputActionMap.cs`, `Engine/Serialization/GameplayInputActionMapSerializer.cs`). `InputManager` exposes `IsActionDown`, one-frame `WasActionPressed`/`WasActionReleased`, and `OnActionPressed`/`OnActionReleased` name events, plus `FlushActions()` for play/stop transitions (`Engine/Runtime/InputManager.cs:51-96`). Authored gameplay code uses `InputActionComponent`, whose `OnPressed`/`OnReleased` `GameEvent`s fire while playing; `InputActionSystem` polls actions, re-baselines while stopped, and never fires outside play mode (`Engine/ECS/Components/InputActionComponent.cs`, `Engine/ECS/Systems/InputActionSystem.cs:13-51`).
- **Camera:** `Camera2D` builds a translate/rotate/scale/center view matrix and inverts it for `ScreenToWorld` (`Engine/Utilities/Camera2D.cs:24-53`). Screen conversions are origin-aware: `ScreenToWorld` subtracts `Viewport.X/Y` before the inverse transform and `WorldToScreen` adds it after (`:37-53`), so a letterboxed game rectangle maps raw device pixels correctly; origin-free viewports keep the legacy behavior. A renderer sets the session viewport at initialization (`Engine.Desktop/MonoGameFrameRenderer.cs:32-41`).
- **Runtime camera:** while playing, each scene's built-in `CameraSystem` writes the authored `GameCameraComponent` into that scene's own `ActiveCamera` — never the shared editor camera — and sets `GameScene.HasActiveCamera`; when play ends (or no usable camera exists) the flag drops and renderers fall back to `SessionGlobals.EditorCamera` (`Engine/ECS/Systems/CameraSystem.cs:25-86`, `Engine/ECS/GameScene.cs:69-72`). The frontend renderer selects `PlayModeActive && scene.HasActiveCamera ? scene.ActiveCamera : session.EditorCamera` (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:86-93`); editor framing, gizmos, and paint always use the editor camera. Component fields follow the recorded Alpha set: `IsPrimary` (first added camera wins; a primary displaces a non-primary), `Zoom` (multiplier), `Rotation` (radians) with `IgnoreRotation`, `FollowTarget`/`FollowOffset`/`FollowSmoothing` (exponential damping; 0 snaps), `LimitEnabled` + four int limits with `LimitSmoothed` (false eases to the boundary, true hard-clamps the smoothed point), `DeadZone`, `Offset`, `SnapToPixels`; `TargetPosition`/`Position` are runtime-only diagnostics (`[Ignore]`ed, never serialized). A new play session re-seeds camera state from the authored transforms (`Engine.Tests/CameraSystemTests.cs`, 12 facts). DesktopGL's renderer applies no camera transform yet (pre-existing); WinForms is frozen.
- **Audio:** every scene's built-in `AudioSystem` owns one voice per `AudioComponent` (one component per entity). Gameplay playback runs in `Update` only while `Context.PlayState` is true (`UsedInEditor = false`); `SystemsManager.Render` always runs and hands the system a `ContentManager` plus the always-on `TickWhenNotPlaying` tick, which releases gameplay voices once the simulation is not playing (stopped or paused until the pause rework) while editor previews keep playing (`Engine/ECS/Systems/AudioSystem.cs:86-158`). `RequestPreview`/`StopPreview` are the editor entry points, now driven by the React Inspector's Audio card preview/stop buttons through the `audio.preview`/`audio.stopPreview` backend commands (`Editor.Backend/Audio/AudioCommands.cs:34-57`, registered at `Engine.Frontend/Host/EditorBackendHost.cs:109`): preview resolves the selected entity's `AudioComponent` (by `componentTypeName` when given, else the first attached), requires a committed `SoundPath`, and plays through `AudioSystem.RequestPreview`; both commands are `MutatesScene: false` with no emitted events, so previews never mark the scene dirty. Load failures surface as command failures (`Engine.Backend` tests: `Editor.Backend.Tests/AudioCommandsTests.cs`, 6 facts over an injected fake clip bank). A dedicated audio tool window is not planned for Alpha v1 (author decision, 2026-11-30); `RequestPlay`/`StopComponent` back the parameterless `AudioComponent.Play`/`Stop` that GameEvents (e.g. an `InputActionComponent` press) can invoke (`Engine/ECS/Components/AudioComponent.cs:16-70`, `Engine/ECS/Systems/AudioSystem.cs:160-221`). Clips load lazily per component through `AssetManager.GetContentRelativePath` ("beep" → "Audio/beep") into a `SoundEffectInstance` (`Engine/Runtime/AudioPlayback.cs:12-93`); the `SoundEffect` itself stays ContentManager-owned and is never disposed, and disposing the system or `SystemsManager.ShutdownAll` (scene deactivate/unload/host shutdown) releases only the voices. One voice per entity is the Alpha shape: `GetComponent<AudioComponent>` returns the entity's first audio component. Tests: `Engine.Tests/AudioSystemTests.cs` (fakes replace the `IAudioClipBank`, so no audio device is needed).
- **Animation:** every scene's built-in `AnimationSystem` advances each `AnimationComponent` while playing (`UsedInEditor = false`) and pushes the current slice onto the entity's sprite through the sprite's runtime-only override surface — authored sprite/sheet state is never mutated; stopping the simulation clears overrides and reseeds each animation's start frame (`Engine/ECS/Systems/AnimationSystem.cs:57-176`). `AnimationComponent` carries `SpriteSheetPath` (asset key into the Spritesheets folder), `Frames` (serialized `List<int>` of slice indices; **empty plays every cell of the bound sheet in row-major order** — the slicer already arranges them), `Fps`/`Speed`/`Loop`/`Playing`, and a 0-based `CurrentFrame` start frame; its `OnEnabled` auto-adds an enabled `SpriteComponent` when the entity has none, and `OnDisabled` hands the authored look back via `Sprite.ResetToDefault()` (`Engine/ECS/Components/AnimationComponent.cs:13-99`). Sheets resolve through a settable `SheetResolver` seam (default: `Spritesheet.TryLoad` + `LoadTexture` via the `ContentManager` from `SystemsManager.Render`); out-of-range slices skip with one warning, and a missing sheet keeps the sprite's authored look. Tests: `Engine.Tests/AnimationTests.cs` (13 facts incl. loop/stop/fps/speed and the both-orders sprite-import regression).
- **Project resolution (letterbox):** The letterbox is the set of dark bars around the game picture when the window's shape does not match the project's authored aspect ratio — the same effect as the bars around a widescreen movie on a different-shaped screen. The game always renders inside the centered rectangle whose aspect matches `TargetWidth/TargetHeight`; the bars are passive filler and scene content is clipped at the game-area edge, so sprites never stretch and never draw over the bars. DesktopGL opens its window at the authored size, so a normal run shows no bars at all; they only appear when the window shape disagrees with the project setting. Behavior in detail: `ProjectManifest.Rendering.TargetWidth/TargetHeight` (default 1280x720) is the authored game framing (`Engine/Serialization/ProjectManifest.cs:23-26`). `ViewportLayout.Fit` computes the largest centered game rectangle with that aspect inside a host rectangle and falls back to the full host when the target is non-positive (`Engine/Runtime/ViewportLayout.cs:21-43`). The native editor viewport applies the fit before gizmo/paint input and keeps it as the GPU viewport for the whole frame; bars are a darkened canvas clear over the full back buffer and the game area is restored to full afterward (`Engine.Frontend/Viewport/FrontendGame.cs:146-160`, `:257-272`, `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:52-141`). DesktopGL sizes its window to the target resolution at startup and letterboxes if the window is resized (`Engine.Desktop.Host/DesktopGame.cs:75-84`, `Engine.Desktop.Host/MonoGameFrameRenderer.cs:50-78`). Unit coverage: `Engine.Tests/ViewportLayoutTests.cs`, `Engine.Tests/Camera2DTests.cs`; wiring source contracts: `Engine.Frontend.Tests/FrontendViewportRendererTests.cs`. A pixel-level GUI/DesktopGL letterbox smoke on a scratch project is still open under A15.
- **Assets:** `GetContentRelativePath("foo", AssetType.Texture)` returns `Textures/foo` with no `Content/Assets` prefix (`Engine/Utilities/AssetManager.cs:92-103`), while `GetAbsolutePhysicalPath` builds `<BinPath>/Content/Assets/Textures/foo.xnb` from the injected/default context (`:108-123`). Key discovery also accepts a context (`:57-84`). Path conventions are covered in [09-build-and-content.md](09-build-and-content.md).
- **Logging:** `Log.Info/Warning/Error/Print` format a timestamped message, write to debug output, and raise `OnLogMessage` for UI listeners (`Engine/Utilities/Log.cs:19-65`).
- **World metrics:** `GameWorldManager.TileSize` defaults to `32` and is read by the `Map` constructor (`Engine/Runtime/GameWorldManager.cs:12-18`, `Engine/Gameplay/Map.cs:195-200`).

`MockGame` is a deliberately empty `Game` subclass (`Engine/Utilities/MockGame.cs:26-45`) whose XML comment warns that it is an external dev-branch sentinel with no behaviour of its own (`:26-29`). According to the project author, this exists to support an **experimental dev branch of MonoGame with a hot content loader**: the content builder requires a `Game` instance reference, even though that instance's own state — and the folder it is associated with — has nothing to do with the assets being reloaded. `MockGame` is a **pure sentinel**: it does nothing beyond satisfying that requirement and must not be deleted or wired to gameplay. Its consumer is outside this repository, which is why no in-repo call sites exist. See [09-build-and-content.md §4.4](09-build-and-content.md) for the full pipeline picture.

## GameHost: the shared frame loop

**Status:** `Working` for input, manifest scene loading, manager lifecycle, ordered active-scene update/fixed tick/render, and shutdown. Runtime asset loading is a separate editor-led workflow.

`GameHost` accepts optional context, session, renderer, and `SceneManager`; defaults are the static context bridge, a fresh session, `NullFrameRenderer`, and a new `SceneManager` (`Engine/Runtime/GameHost.cs:44-59`). `Initialize()` calls `Renderer.Initialize(Session)` once (`:71-79`).

Disk loading stays with the host. `LoadScene(path, database)` is a compatibility overload that replaces the scene set with one loaded scene (`:84-93`); `LoadScene(name, path, database, loadOrder)` calls `SceneSerializer.LoadScene`, registers the scene, and records its source path/database (`:99-122`). `LoadManifestScenes` resolves `RegisteredScenes` through `ProjectLayout`, validates every file before clearing the set, registers scenes in manifest order, and activates `StartupScene`; missing registered files and invalid startup values throw (`Engine/Runtime/GameHost.cs:130-189`). `RegisterScene`, `ActivateScene`, `DeactivateScene`, `UnloadScene`, and `ClearScenes` expose registry operations (`:191-225`). `AttachScene` remains a compatibility path that registers one scene with no source path, so `scene.reload` refuses it (`:231-243`, `:270-288`).

Each frame, `Update(deltaTime, beforeSceneUpdate, captureInput = true)` refreshes input unless the caller already captured it, initializes and updates managers for each active scene in load order, invokes the host-specific callback once, then updates each active scene; with zero active scenes it returns without calling the callback (`:297-317`). `TickUpdate` and `Render` iterate active scenes in the same order (`:319-329`), `RunFrames` drives all three entry points (`:331-341`), and `Shutdown` shuts down all registered managers and the renderer (`:343-352`). The editor uses `beforeSceneUpdate` for gizmo input and its fixed-tick accumulator; DesktopGL uses it for physics stepping (`Editor/MGWindowControl.cs:100-115`; `Engine.Desktop/Game1.cs:121-129`).

```mermaid
sequenceDiagram
    participant Host as GameHost
    participant Session as SessionGlobals / IInputSource
    participant Managers as SceneManager / ManagersManager
    participant Scene as GameScene (each active)
    participant Renderer as IFrameRenderer

    Host->>Renderer: Initialize(session)
    loop per frame
        Host->>Session: UpdateInput()
        loop each active scene in load order
            Host->>Managers: Initialize once; Update(deltaTime) when active
        end
        Host->>Host: beforeSceneUpdate callback (host-specific)
        loop each active scene in load order
            Host->>Scene: Update(deltaTime, PlayState)
            Host->>Scene: TickUpdate(fixedDelta, PlayState)
            Host->>Renderer: Render(scene, session)
        end
    end
    Host->>Managers: Shutdown all registered scenes
    Host->>Renderer: Shutdown()
```

`Context.ActiveScene` is refreshed to the lowest-load-order active scene for frozen single-scene callers (`Engine/Runtime/GameHost.cs:61-65`, `:450-453`).

## SceneManager: registry, not scene loading

**Status:** `Working` for named additive scenes; disk loading intentionally lives in `GameHost`.

`SceneManager` is an instance supplied to `GameHost`. Each registration has a case-insensitive name, `GameScene`, unique load order, active flag, optional source path, and optional `DatabaseManager`; duplicate names or load orders are rejected (`Engine/Runtime/SceneManager.cs:17-67`, `:119-141`). `Activate`, `Deactivate`, `Unload`, and `Clear` mutate the active/registered sets, with manager shutdown on deactivation and unload (`:69-95`). `GetActiveScenes` returns active scenes ordered by load order then name, and `PrimaryActiveScene`/`PrimaryActiveSceneName` expose the first one (`:47-49`, `:107-112`, `:186-192`).

The current class has no `LoadScene`/`PreLoadScene` or static active/next slots: the A1 additive-scene runtime work removed the old TODO methods instead of wiring them. Disk loading is `GameHost.LoadScene` and `GameHost.LoadManifestScenes` (`Engine/Runtime/GameHost.cs:81-189`); `SceneManager` never touches the filesystem.

## GameManager: hooks with a host caller

**Status:** `Partial` — hooks are driven by the host-owned `SceneManager` across active scenes; `IsPersistent` remains inert.

`GameManager` declares scene context, `IsActive`, `IsPersistent`, and three abstract lifecycle methods (`Engine/Runtime/GameManager.cs:11-37`):

```csharp
// Lifecycle Initialization Hook. The host-owned SceneManager calls this
// once before the first update for each active registered manager.
public abstract void Initialize();

// The high-level execution tick. Unlike systems, this doesn't automatically loop through 
// GameObjects; it runs once per frame to update overarching state logic.
// <param name="deltaTime">Time elapsed in seconds since the last frame tick.</param>
public abstract void Update(float deltaTime);

// Lifecycle Shutdown Hook. SceneManager calls this on deactivation, unload,
// or host shutdown so subscriptions can be released once per manager.
public abstract void Shutdown();
```

`SceneManager.InitializeSceneManagers` assigns `ContextScene` and calls `Initialize()` once per active manager; `UpdateSceneManagers` calls `Update(deltaTime)` for active managers (`Engine/Runtime/SceneManager.cs:143-166`). `ShutdownSceneManagers` calls `Shutdown()` on deactivation, unload, and host shutdown, using initialized/shut-down sets so a manager is not shut down twice (`:168-184`, `Engine/Runtime/GameHost.cs:343-352`). `IsPersistent` still has no consumer (`Engine/Runtime/GameManager.cs:21`; test evidence at `Engine.Tests/HeadlessHostTests.cs:124-140`).

The registry is functional and is used: the editor registers user-defined manager subclasses with `scene.Managers.AddManager(newManager)` (`Editor/Form1.cs:1398-1481`, `AddManager` call at `:1451`), `AddManager` rejects duplicate concrete types, `GetManager<T>()` uses `OfType<T>().FirstOrDefault()`, and `GetRegisteredManagers()` exposes the list used by serialization (`Engine/ECS/Managers/ManagersManager.cs:23-54`, `Engine/Serialization/SceneSerializer.cs:133-139`). `RemoveManager` is available (`Engine/ECS/Managers/ManagersManager.cs:56-62`).

## GameScene: the real container and frame API

A `GameScene` constructor accepts optional `IEngineContext`, `DatabaseManager`, and `SessionGlobals`; externally supplied databases are not reloaded from disk, and locally created ones load from `Context.DatabasePath` (`Engine/ECS/GameScene.cs:62-90`, `:105-123`). It always ensures at least one `25 x 19` map exists (`:85-89`). Spawning helpers and `AddGameObject` create/register entities, with runtime-created ownership passed explicitly rather than read from editor play state (`:153-212`). `FinalizeInitialization()` re-points scene references and rebuilds caches (`Engine/ECS/GameScene.cs:126-137`), with `resetContextSceneInManagers()` as an alias (`:286-289`).

Its "main loop execution" region is three forwarding methods — the host owns timing, manager iteration, and rendering (`Engine/ECS/GameScene.cs:267-284`):

```csharp
public void Update(float deltaTime, bool playModeActive = false)
{
    Systems.Update(deltaTime, playModeActive);
}
```

Scene files are loaded into this container by `SceneSerializer.LoadScene`, which constructs a `GameScene` with the supplied context, database manager, and session, restores maps/managers/systems, rebuilds entities and references, then calls `FinalizeInitialization()` (`Engine/Serialization/SceneSerializer.cs:147-169`, `:210-245`, `:337`). The editor resolves the configured startup scene and assigns the result to `EditorContextManager.ActiveLoadedScene` (`Editor/Form1.cs:338-360`); `GameHost` registers the loaded scene by name and refreshes `Context.ActiveScene` from the active set (`Engine/Runtime/GameHost.cs:99-122`, `:450-453`).

## Editor delegation

**Status:** `Working` — the editor viewport delegates to `GameHost`; editor-only gizmos remain in `Editor/`. The React host exposes Play/Pause/Stop controls that send `simulation.play/pause/stop` and derives availability and the visible mode strip only from `SimulationStateChanged` payload mode (`Editor.Backend/Scenes/SimulationCommands.cs:19-44`, `Engine.Frontend/frontend/src/components/EditorShell.jsx:5-10`, `:52-55`, `:116-141`, `:186-209`); a reproducible UIA smoke clicked through all four transitions with matching backend events (`.superpowers/sdd/phase5-6-alpha-completion/task-3.1-smoke.log`). A native viewport mode receiver also exists, but the ECS system gate is staged rather than live (`Engine.Frontend/Shell/SimulationStateBridge.cs:23-29`, `Engine.Frontend/Shell/EditorShellController.cs:304-309`).

`MGWindowControl` constructs a `GameHost` with the editor context, `SessionGlobals`, and an editor-only `EditorFrameRenderer` (`Editor/MGWindowControl.cs:64`). Its `Update` calls `_host.Update(clampedDelta, ...)` with a callback that runs the 60 Hz physics accumulator only in play mode, and its `Draw` calls `_host.Render()` (`:100-129`). The `EditorFrameRenderer` implements `IFrameRenderer` and draws editor overlays around the shared scene/system render calls (`:269-289`). Simulation controls are editor-side: `StartSimulation`, `pauseSimulation`, and `StopSimulation` toggle flags, reset physics transforms/states, and clean up runtime-created entities (`:171-216`). `EditorContextManager.PlayState` bridges to `EngineContext.Current.PlayState`, which the host passes into scene updates (`Editor/Services/EditorContextManager.cs:23-27`; `Engine/Runtime/GameHost.cs:313`).

## DesktopGL front end

**Status:** `Working` for project boot, content mount, gameplay load, and manifest scenes; `Partial` for packaging/publish and pixel acceptance.

`Engine.Desktop.Host` owns the reusable game shell; the checked-in `Engine.Desktop` executable is a thin sample wrapper (`Engine.Desktop/Program.cs:1-10`). `DesktopGame` resolves launch options (`--project`, then `TESSERACT2D_PROJECT_ROOT`, then walk-up discovery for `Content/ProjectManifest.db`; `--scene`/`TESSERACT2D_SCENE` for a scene override) through `DesktopLaunchOptions` (`Engine/Runtime/DesktopLaunchOptions.cs:48-130`). `Initialize` then creates an `EngineContext`, loads `ProjectManifest.db` through the shared reader whenever a project root is known (including when a scene override is present), sets it as `EngineContext.Current`, mounts `<content>/Bin/Content` as `Content.RootDirectory`, and force-loads the configured gameplay assembly before creating the `SessionGlobals`, `MonoGameFrameRenderer`, and `GameHost` (`Engine.Desktop.Host/DesktopGame.cs:46-162`). A missing manifest, content root, or gameplay assembly degrades to a logged warning instead of a crash (the missing assembly leaves custom script types unresolved). The window is sized to `Rendering.TargetWidth/TargetHeight` when a manifest supplies them and is user-resizable so the letterbox stays observable. A scene override replaces the manifest scene set while the project context (content, databases, target resolution) still applies; otherwise a manifest triggers `LoadManifestScenes`, and a missing manifest falls back to an empty attached scene. Play state is enabled, one priming render wires the `ContentManager` into audio/animation before the first update, and the host shuts down on exit (`:115-128`). `Update` delegates to `_host.Update` with a fixed-step physics callback; `Draw` delegates to `_host.Render` (`:136-163`). A WinExe has no console, so engine logs are mirrored to `<project>/Temp/desktop.log` (or next to the host when there is no project) (`Engine.Desktop.Host/DesktopLogFile.cs:12-80`). `MonoGameFrameRenderer` clears dark bars over the full back buffer, letterboxes to the project target resolution (`ViewportLayout.Fit`), draws the cornflower game area inside the fit viewport, renders the scene and systems, then world and screen UI, and restores the full viewport in `finally` (`Engine.Desktop.Host/MonoGameFrameRenderer.cs:32-81`).

Generated Desktop projects own the executable: `SolutionGenerator` writes `Source/<Name>.Desktop` with a `Program.cs` that parses the same launch options and sets `GameplayAssemblyName = "<Name>.Gameplay"`, and links `Engine.Desktop.Host` plus `<Name>.Gameplay` at compile time (`Engine/Serialization/SolutionGenerator.cs:126-190`). The gameplay DLL is copied next to the exe by the project reference, so the runtime never guesses the editor's `bin/Debug` output path. Content is still editor-built: run the project once in the editor before launching the standalone exe.

Verified by running a copy of the `Fonts` project (2026-12-02): discovery found the root from the exe folder, the content root mounted, `Fonts.Gameplay` loaded, one manifest scene (`Main`) loaded with its tile database and map, and the UI font and custom script types resolved with no unresolved-type warnings. The `Fonts` fixture also contains an invalid `Content/Assets/Scripts/12.cs` (class named `12`), which breaks its gameplay build independently of the host; the verification copy removed it.

## Hot reload policy

**Status:** `Working` as an explicit host policy; live-instance rehydration is deliberately not attempted.

`GameHost.NotifyAssemblyReloaded()` sets `HotReloadState.ReloadRequired` and raises `HotReloadStateChanged`; existing component instances keep their old assembly types (`Engine/Runtime/GameHost.cs:249-252`, `:455-462`). `TryExecuteCommand("scene.reload")` reloads the primary active scene from its recorded source path; attached scenes without a path fail with `InvalidOperationException` (`:254-288`, `Engine.Tests/HeadlessHostTests.cs:142-167`). WinForms script rebuilds still refresh the editor UI only and are not wired to this host event (`Editor/Form1.cs:216-260`).

## Gotchas / Known Limitations

- `GameManager.IsActive` is consulted by `SceneManager`; `IsPersistent` is not (`Engine/Runtime/GameManager.cs:17-21`, `Engine/Runtime/SceneManager.cs:143-166`).
- `SceneManager` has no serialized loading methods and no static active/next slots. Disk loading is host-owned (`Engine/Runtime/GameHost.cs:81-189`); a scene added by `AttachScene` has no source path and cannot be reloaded.
- Active scenes are sorted by load order then name, so non-contiguous/custom load orders remain deterministic; duplicate names and duplicate load orders are rejected instead of auto-incremented (`Engine/Runtime/SceneManager.cs:51-67`, `:186-192`).
- `AddManager` throws on a duplicate concrete type rather than replacing it (`Engine/ECS/Managers/ManagersManager.cs:30-34`).
- `GameScene` alone does not drive a frame; the host owns timing, physics stepping, and rendering (`Engine/Runtime/GameHost.cs:297-341`; `Engine/ECS/GameScene.cs:267-284`).
- With zero active scenes, `GameHost.Update`, `TickUpdate`, and `Render` do nothing, so deactivation/reload workflows keep running without throwing (`Engine/Runtime/GameHost.cs:297-325`).
- Static `EngineContext.Current`, `SessionGlobals.Current`, and `Globals.Current` remain compatibility bridges; new engine code should use injection (`Engine/Runtime/EngineContext.cs:48-52`, `Engine/Runtime/SessionGlobals.cs:17`).
- Asset key helpers still disagree about whether paths include `Content/Assets` and whether extensions are stripped, so load-path bugs remain common (`Engine/Utilities/AssetManager.cs:92-123`); see [09-build-and-content.md](09-build-and-content.md).
- Hot reload reports `ReloadRequired` but does not rehydrate instances; `scene.reload` is a scene-file reload, not an in-place type swap (`Engine/Runtime/GameHost.cs:249-288`).
- `MockGame` intentionally does not implement a boot sequence — it is a stand-in `Game` for an external experimental hot content loader, not a host. It has no in-repo call sites by design (`Engine/Utilities/MockGame.cs:26-45`).
- iOS, Android, Web, and Multiplatform hosts remain template-level; DesktopGL is the only maintained standalone host (`Engine.Ios/Game1.cs:23`, `Engine.Web/Engine.WebGame.cs:37`).

## See also

- [00-status-and-scope.md](00-status-and-scope.md)
- [01-architecture.md](01-architecture.md)
- [02-ecs.md](02-ecs.md)
- [03-projects-and-serialization.md](03-projects-and-serialization.md)
- [07-editor-internals.md](07-editor-internals.md)
- [09-build-and-content.md](09-build-and-content.md)
- [10-known-issues.md](10-known-issues.md)
- [14-alpha-todo.md](14-alpha-todo.md) — active task list for the current target, including additive scene runtime
- [11-health-todo.md](11-health-todo.md) — archived hardening pass for runtime, `SceneManager`, and manager lifecycle
