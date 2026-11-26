# Runtime

This document describes the runtime as it executes today. `GameScene` is the scene container, `GameHost` owns the shared frame loop and a host-local `SceneManager` registry, and both the WinForms editor viewport and the DesktopGL front end delegate common update/tick/render work to it. Disk loading stays in the host: `GameHost.LoadManifestScenes` calls `SceneSerializer.LoadScene`, registers named scenes, and activates the manifest startup scene. `SceneManager` no longer has serialized `LoadScene`/`PreLoadScene` methods. DesktopGL can boot from a project manifest, but runtime asset loading and visual confirmation remain open. See [01-architecture.md](01-architecture.md) for layering intent, [02-ecs.md](02-ecs.md) for systems and manager internals, and [12-future-roadmap.md §3.7](12-future-roadmap.md) for scene-switching scope.

**Status:** `Working` for context, session state, manifest config, shared host, additive scene registry, and ordered multi-scene frames; `Partial` for DesktopGL content/GUI verification; serialized loading on `SceneManager` is not implemented by design.

## Runtime services at a glance

| Service | Role | Status | Evidence |
| --- | --- | --- | --- |
| `GameScene` | Scene container: entities, systems, managers, physics, databases, maps, update/render entry points | Partial | `Engine/ECS/GameScene.cs:62-90`, `:105-134`, `:269-282` |
| `IEngineContext` / `EngineContext` | Injectable per-host project context, manifest, and path helpers with static compatibility bridge | Working | `Engine/Runtime/EngineContext.cs:13-43`, `:48-93` |
| `SessionGlobals` | Per-session input source, `InputManager`, editor camera, viewport | Working | `Engine/Runtime/SessionGlobals.cs:11-41` |
| `GameHost` | Shared frame loop, manifest scene loading, activation, reload, and ordered render dispatch | Working | `Engine/Runtime/GameHost.cs:44-65`, `:81-189`, `:191-288`, `:295-349` |
| `IFrameRenderer` / `IInputSource` | Platform presentation and input boundaries | Working | `Engine/Runtime/IFrameRenderer.cs:5-16`; `Engine/Runtime/IInputSource.cs` |
| `GameManager` | Per-scene service with `Initialize`/`Update`/`Shutdown` and inert `IsPersistent` | Partial | `Engine/Runtime/GameManager.cs:11-37`; `Engine/Runtime/SceneManager.cs:143-184` |
| `ManagersManager` | Duplicate-guarded registry and `GetManager<T>()` lookup | Working | `Engine/ECS/Managers/ManagersManager.cs:23-54` |
| `SceneManager` | Instance registry of named, load-ordered active scenes; no disk I/O | Working | `Engine/Runtime/SceneManager.cs:15-141`, `:186-192` |
| `Globals` | Static compatibility shim over the current `SessionGlobals` | Partial | `Engine/Runtime/Globals.cs:10-43`, `Engine/Runtime/SessionGlobals.cs:17` |
| `InputManager` | Mouse/keyboard polling with snapshot-based events | Working (host-driven) | `Engine/Runtime/InputManager.cs:14-89`, `Engine/Runtime/SessionGlobals.cs:39-41` |
| `Camera2D` | Position/zoom/rotation, view matrix, screen↔world transforms | Working | `Engine/Utilities/Camera2D.cs:14-48` |
| `AssetManager` | Asset-type → subfolder mapping, content keys, physical paths | Partial | `Engine/Utilities/AssetManager.cs:57-123` |
| `ProjectPaths` | Canonical gameplay script source and compiler output paths | Working | `Engine/Runtime/ProjectPaths.cs:10-43` |
| `ProjectLayout` | Manifest-aware manifest/content/scene/script/database path resolution with canonical fallbacks | Working | `Engine/Runtime/ProjectLayout.cs:16-114`, `:121-203` |
| `Log` | Severity-tagged diagnostic event bus | Working | `Engine/Utilities/Log.cs:9-65` |
| `GameWorldManager` | Global `TileSize` consumed by `Map` | Partial | `Engine/Runtime/GameWorldManager.cs:10-18`, `Engine/Gameplay/Map.cs:195-200` |
| `MockGame` / `MockGraphicsDeviceService` | Pure placeholder `Game` instance required by an experimental MonoGame hot content loader | Experimental | `Engine/Utilities/MockGame.cs:11-45`; sentinel comment at `:26-29` |

## Context and session state

`IEngineContext` owns project root/name/manifest, `PlayState`, `SelectedTileIndex`, `ActiveScene`, and path helpers (`Engine/Runtime/EngineContext.cs:13-43`). `EngineContext` is the mutable implementation: manifest-aware paths are computed by `ProjectLayout` with `ProjectPaths` as the script-output fallback (`:67-93`, `Engine/Runtime/ProjectLayout.cs:95-114`). It exposes a static `Current` compatibility bridge for code not yet injected (`:48-54`). Hosts should create one context per session; the frozen WinForms editor keeps its existing static API by delegating to that bridge and mounts the shared manifest reader (`Editor/Services/EditorContextManager.cs:10-17`, `:91-120`).

`SessionGlobals` owns `InputManager`, `EditorCamera`, `Viewport`, and the current `IInputSource`; its static `Current` is another compatibility shim (`Engine/Runtime/SessionGlobals.cs:11-41`). Built-in UI input is constructed from these injected session services rather than static globals (`Engine/ECS/Managers/SystemsManager.cs:88`). `Globals.Current` can point at a session for older WinForms callers (`Engine/Runtime/Globals.cs:10-43`).

- **Input:** `SessionGlobals.UpdateInput()` calls `InputManager.Update()` (`Engine/Runtime/SessionGlobals.cs:39-41`); `InputManager.Update` refreshes mouse then keyboard state and raises left down/up, mouse moved with delta, and key down/up/held events (`Engine/Runtime/InputManager.cs:14-89`). Desktop uses `MonoGameInputSource` (`Engine.Desktop/Game1.cs:79`); headless hosts can use `NullInputSource`.
- **Camera:** `Camera2D` builds a translate/rotate/scale/center view matrix and inverts it for `ScreenToWorld` (`Engine/Utilities/Camera2D.cs:24-48`). A renderer sets the session viewport at initialization (`Engine.Desktop/MonoGameFrameRenderer.cs:26-30`).
- **Assets:** `GetContentRelativePath("foo", AssetType.Texture)` returns `Textures/foo` with no `Content/Assets` prefix (`Engine/Utilities/AssetManager.cs:92-103`), while `GetAbsolutePhysicalPath` builds `<BinPath>/Content/Assets/Textures/foo.xnb` from the injected/default context (`:108-123`). Key discovery also accepts a context (`:57-84`). Path conventions are covered in [09-build-and-content.md](09-build-and-content.md).
- **Logging:** `Log.Info/Warning/Error/Print` format a timestamped message, write to debug output, and raise `OnLogMessage` for UI listeners (`Engine/Utilities/Log.cs:19-65`).
- **World metrics:** `GameWorldManager.TileSize` defaults to `32` and is read by the `Map` constructor (`Engine/Runtime/GameWorldManager.cs:12-18`, `Engine/Gameplay/Map.cs:195-200`).

`MockGame` is a deliberately empty `Game` subclass (`Engine/Utilities/MockGame.cs:26-45`) whose XML comment warns that it is an external dev-branch sentinel with no behaviour of its own (`:26-29`). According to the project author, this exists to support an **experimental dev branch of MonoGame with a hot content loader**: the content builder requires a `Game` instance reference, even though that instance's own state — and the folder it is associated with — has nothing to do with the assets being reloaded. `MockGame` is a **pure sentinel**: it does nothing beyond satisfying that requirement and must not be deleted or wired to gameplay. Its consumer is outside this repository, which is why no in-repo call sites exist. See [09-build-and-content.md §4.4](09-build-and-content.md) for the full pipeline picture.

## GameHost: the shared frame loop

**Status:** `Working` for input, manifest scene loading, manager lifecycle, ordered active-scene update/fixed tick/render, and shutdown. Runtime asset loading is a separate editor-led workflow.

`GameHost` accepts optional context, session, renderer, and `SceneManager`; defaults are the static context bridge, a fresh session, `NullFrameRenderer`, and a new `SceneManager` (`Engine/Runtime/GameHost.cs:44-59`). `Initialize()` calls `Renderer.Initialize(Session)` once (`:71-79`).

Disk loading stays with the host. `LoadScene(path, database)` is a compatibility overload that replaces the scene set with one loaded scene (`:84-93`); `LoadScene(name, path, database, loadOrder)` calls `SceneSerializer.LoadScene`, registers the scene, and records its source path/database (`:99-122`). `LoadManifestScenes` resolves `RegisteredScenes` through `ProjectLayout`, validates every file before clearing the set, registers scenes in manifest order, and activates `StartupScene`; missing registered files and invalid startup values throw (`Engine/Runtime/GameHost.cs:130-189`). `RegisterScene`, `ActivateScene`, `DeactivateScene`, `UnloadScene`, and `ClearScenes` expose registry operations (`:191-225`). `AttachScene` remains a compatibility path that registers one scene with no source path, so `scene.reload` refuses it (`:231-243`, `:270-288`).

Each frame, `Update(deltaTime, beforeSceneUpdate)` refreshes input, initializes and updates managers for each active scene in load order, invokes the host-specific callback once, then updates each active scene; with zero active scenes it returns without calling the callback (`:295-314`). `TickUpdate` and `Render` iterate active scenes in the same order (`:316-326`), `RunFrames` drives all three entry points (`:328-338`), and `Shutdown` shuts down all registered managers and the renderer (`:340-349`). The editor uses `beforeSceneUpdate` for gizmo input and its fixed-tick accumulator; DesktopGL uses it for physics stepping (`Editor/MGWindowControl.cs:100-115`; `Engine.Desktop/Game1.cs:121-129`).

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

The current class has no `LoadScene`/`PreLoadScene` or static active/next slots: the Phase 3 rewrite removed the old TODO methods instead of wiring them. Disk loading is `GameHost.LoadScene` and `GameHost.LoadManifestScenes` (`Engine/Runtime/GameHost.cs:81-189`); `SceneManager` never touches the filesystem.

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

`SceneManager.InitializeSceneManagers` assigns `ContextScene` and calls `Initialize()` once per active manager; `UpdateSceneManagers` calls `Update(deltaTime)` for active managers (`Engine/Runtime/SceneManager.cs:143-166`). `ShutdownSceneManagers` calls `Shutdown()` on deactivation, unload, and host shutdown, using initialized/shut-down sets so a manager is not shut down twice (`:168-184`, `Engine/Runtime/GameHost.cs:340-349`). `IsPersistent` still has no consumer (`Engine/Runtime/GameManager.cs:21`; test evidence at `Engine.Tests/HeadlessHostTests.cs:124-140`).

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

**Status:** `Working` — the editor viewport delegates to `GameHost`; editor-only gizmos and simulation controls remain in `Editor/`.

`MGWindowControl` constructs a `GameHost` with the editor context, `SessionGlobals`, and an editor-only `EditorFrameRenderer` (`Editor/MGWindowControl.cs:64`). Its `Update` calls `_host.Update(clampedDelta, ...)` with a callback that runs the 60 Hz physics accumulator only in play mode, and its `Draw` calls `_host.Render()` (`:100-129`). The `EditorFrameRenderer` implements `IFrameRenderer` and draws editor overlays around the shared scene/system render calls (`:269-289`). Simulation controls are editor-side: `StartSimulation`, `pauseSimulation`, and `StopSimulation` toggle flags, reset physics transforms/states, and clean up runtime-created entities (`:171-216`). `EditorContextManager.PlayState` bridges to `EngineContext.Current.PlayState`, which the host passes into scene updates (`Editor/Services/EditorContextManager.cs:23-27`; `Engine/Runtime/GameHost.cs:313`).

## DesktopGL front end

**Status:** `Partial`.

`Engine.Desktop.Game1` is no longer a stock template: `Initialize` creates an `EngineContext` from optional `TESSERACT2D_PROJECT_ROOT`, loads `ProjectManifest.db` through the shared reader when present, then creates a `SessionGlobals`, `MonoGameFrameRenderer`, and `GameHost` (`Engine.Desktop/Game1.cs:39-84`). `TESSERACT2D_SCENE` remains an explicit file override; otherwise a manifest triggers `LoadManifestScenes`, and a missing manifest or failed load falls back to an empty attached scene with a log entry (`:86-105`). Play state is enabled and the host shuts down on exit (`:107-109`). `Update` delegates to `_host.Update` with a fixed-step physics callback; `Draw` delegates to `_host.Render` (`:112-138`). `MonoGameFrameRenderer` clears to cornflower blue, renders the scene and systems, then draws world and screen UI (`Engine.Desktop/MonoGameFrameRenderer.cs:26-48`).

This is a real MonoGame DesktopGL window that can register and render manifest scenes through the shared host. It does not yet build gameplay assemblies or mount manifest content assets; those remain editor-led workflows. Manual GUI launch/visual confirmation was not possible in the headless verification session; headless frames, the 107-fact suite, and all maintained builds are green.

## Hot reload policy

**Status:** `Working` as an explicit host policy; live-instance rehydration is deliberately not attempted.

`GameHost.NotifyAssemblyReloaded()` sets `HotReloadState.ReloadRequired` and raises `HotReloadStateChanged`; existing component instances keep their old assembly types (`Engine/Runtime/GameHost.cs:249-252`, `:455-462`). `TryExecuteCommand("scene.reload")` reloads the primary active scene from its recorded source path; attached scenes without a path fail with `InvalidOperationException` (`:254-288`, `Engine.Tests/HeadlessHostTests.cs:142-167`). WinForms script rebuilds still refresh the editor UI only and are not wired to this host event (`Editor/Form1.cs:216-260`).

## Gotchas / Known Limitations

- `GameManager.IsActive` is consulted by `SceneManager`; `IsPersistent` is not (`Engine/Runtime/GameManager.cs:17-21`, `Engine/Runtime/SceneManager.cs:143-166`).
- `SceneManager` has no serialized loading methods and no static active/next slots. Disk loading is host-owned (`Engine/Runtime/GameHost.cs:81-189`); a scene added by `AttachScene` has no source path and cannot be reloaded.
- Active scenes are sorted by load order then name, so non-contiguous/custom load orders remain deterministic; duplicate names and duplicate load orders are rejected instead of auto-incremented (`Engine/Runtime/SceneManager.cs:51-67`, `:186-192`).
- `AddManager` throws on a duplicate concrete type rather than replacing it (`Engine/ECS/Managers/ManagersManager.cs:30-34`).
- `GameScene` alone does not drive a frame; the host owns timing, physics stepping, and rendering (`Engine/Runtime/GameHost.cs:295-338`; `Engine/ECS/GameScene.cs:267-284`).
- With zero active scenes, `GameHost.Update`, `TickUpdate`, and `Render` do nothing, so deactivation/reload workflows keep running without throwing (`Engine/Runtime/GameHost.cs:300-326`).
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
- [14-alpha-todo.md](14-alpha-todo.md) — active Alpha v1 work queue, including additive scene runtime
- [11-health-todo.md](11-health-todo.md) — archived hardening pass for runtime, `SceneManager`, and manager lifecycle
