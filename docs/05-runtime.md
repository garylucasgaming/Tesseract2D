# Runtime

**Status:** `Working` (context, session state, manifest config, shared host, additive scene registry, ordered multi-scene frames); `Partial` (DesktopGL content/GUI verification). Serialized disk loading on `SceneManager` is intentionally absent.

## Services

| Service | Role | Status | Anchor |
|---|---|---|---|
| `GameScene` | Scene container: entities, systems, managers, physics, databases, maps, update/render entry points | Partial | `Engine/ECS/GameScene.cs:62-90`, `:105-134`, `:269-282` |
| `IEngineContext` / `EngineContext` | Per-host project context, manifest, path helpers; static `Current` shim | Working | `Engine/Runtime/EngineContext.cs:13-93` |
| `SessionGlobals` | Per-session `IInputSource`, `InputManager`, action map, `EditorCamera`, `Viewport`; static `Current` shim | Working | `Engine/Runtime/SessionGlobals.cs:14-94` |
| `GameHost` | Shared frame loop, manifest scene loading, activation, reload, ordered render dispatch | Working | `Engine/Runtime/GameHost.cs:44-65`, `:81-403` |
| `IFrameRenderer` / `IInputSource` | Platform presentation and input boundaries | Working | `Engine/Runtime/IFrameRenderer.cs:5-16`; `Engine/Runtime/IInputSource.cs` |
| `GameManager` | Per-scene service (`Initialize`/`Update`/`Shutdown`); `IsPersistent` is inert | Partial | `Engine/Runtime/GameManager.cs:11-37`; `SceneManager.cs:143-184` |
| `ManagersManager` | Duplicate-guarded registry and `GetManager<T>()` lookup | Working | `Engine/ECS/Managers/ManagersManager.cs:23-62` |
| `SceneManager` | Instance registry of named, load-ordered active scenes; no disk I/O | Working | `Engine/Runtime/SceneManager.cs:15-192` |
| `Globals` | Static compatibility shim over `SessionGlobals.Current` | Partial | `Engine/Runtime/Globals.cs:10-43` |
| `InputManager` | One snapshot/frame polling, raw edge events, named gameplay action queries/events | Working | `Engine/Runtime/InputManager.cs:8-187`; `SessionGlobals.cs:45-56` |
| `AudioSystem` / `IAudioPlayback` | Per-scene gameplay audio, play-on-start, `Play`/`Stop` events, editor previews, voice release | Working | `Engine/ECS/Systems/AudioSystem.cs:24-269`; `AudioPlayback.cs:12-93` |
| `Camera2D` | View matrix + origin-aware `ScreenToWorld`/`WorldToScreen` | Working | `Engine/Utilities/Camera2D.cs:14-53` |
| `ViewportLayout` | Pure letterbox fit of target resolution into host rectangle | Working | `Engine/Runtime/ViewportLayout.cs:12-58` |
| `AssetManager` | Asset-type → subfolder mapping, content keys, physical paths | Partial | `Engine/Utilities/AssetManager.cs:57-123` |
| `ProjectPaths` / `ProjectLayout` | Canonical script paths and manifest-aware content/scene/database/input path resolution | Working | `Engine/Runtime/ProjectPaths.cs:10-43`; `ProjectLayout.cs:16-247` |
| `Log` | Timestamped diagnostic bus (`OnLogMessage`) | Working | `Engine/Utilities/Log.cs:9-65` |
| `GameWorldManager` | Global `TileSize` (default `32`) read by `Map` | Partial | `Engine/Runtime/GameWorldManager.cs:10-18`; `Gameplay/Map.cs:195-200` |
| `MockGame` | Empty `Game` sentinel for external dev-branch hot content loader; do not wire or delete | Experimental | `Engine/Utilities/MockGame.cs:26-45` |

## Context, Session, and Subsystems

- **Context & Session:** Prefer injecting `IEngineContext` and `SessionGlobals` over `EngineContext.Current`, `SessionGlobals.Current`, or `Globals.Current` (`EngineContext.cs:48-54`, `SessionGlobals.cs:17`, `Globals.cs:10-43`). The former WinForms bridge (`EditorContextManager`) was removed with the editor (2026-12-11).
- **Input:** `SessionGlobals.UpdateInput()` loads `<content-root>/GameplayInput.inputactions` (YAML, not editor `Content/InputActions.json`) on project-root change, flushes held actions on `PlayState` flip, and calls `InputManager.Update()` (`SessionGlobals.cs:45-93`, `ProjectLayout.cs:89-99`). Hosts that pre-capture input pass `captureInput: false` to `GameHost.Update` (`GameHost.cs:348`). `InputActionComponent` `OnPressed`/`OnReleased` `GameEvent`s fire only while playing (`InputActionSystem.cs:13-51`).
- **Camera & Letterbox:** While playing, `CameraSystem` writes `GameCameraComponent` into `GameScene.ActiveCamera` and sets `HasActiveCamera`; when stopped, renderers fall back to `SessionGlobals.EditorCamera` (`CameraSystem.cs:25-86`, `FrontendViewportRenderer.cs:86-93`). `Camera2D` subtracts/adds `Viewport.X/Y` around transforms (`Camera2D.cs:37-53`). `ViewportLayout.Fit` centers `ProjectManifest.Rendering.TargetWidth/TargetHeight` (default 1280×720) inside the host rectangle with dark bars (`ViewportLayout.cs:21-43`, `FrontendGame.cs:146-160`, `MonoGameFrameRenderer.cs:50-78`). **Raycast override (doc 29 §3):** while playing, a scene with an enabled `RaycastViewComponent` + textured square map skips the tile pass and the sprite/lighting composite — `RaycastRenderSystem` drives the frame instead (`GameScene.cs:392-404`, `SystemsManager.cs:411-461`); edit mode keeps the flat 2D view.
- **Audio & Animation:** Both run gameplay updates only while `Context.PlayState` is true (`UsedInEditor = false`) and receive `ContentManager` via `SystemsManager.Render`. Stopping simulation releases gameplay audio voices (keeping editor previews alive via `audio.preview`/`audio.stopPreview`, `MutatesScene: false`) and clears `AnimationSystem` runtime sprite overrides without mutating authored state (`AudioSystem.cs:86-221`, `AudioCommands.cs:34-57`, `AnimationSystem.cs:57-176`). `AnimationComponent.Frames` empty plays all cells in row-major order.

## Frame Loop, Scenes, and Hosts

- **`GameHost`:** `LoadManifestScenes` validates all `RegisteredScenes` via `ProjectLayout` before clearing, registers in manifest order, and activates `StartupScene` (`GameHost.cs:181-240`). `AttachScene` registers a path-less scene (`scene.reload` rejects it, `:282-294`; rejection at `:308-339`). Per frame: `Update` refreshes input → initializes/updates active managers in load order → runs `beforeSceneUpdate` (editor gizmos/accumulator; DesktopGL physics) → updates active scenes → `TickUpdate` → `Render` (`:348-380`). Zero active scenes is a safe no-op. `RefreshPrimaryScene()` keeps `Context.ActiveScene` and `Space.ActiveScene` (BF5) on the lowest-load-order active scene (`:504-508`).
- **`SceneManager`:** Rejects duplicate names (case-insensitive) or load orders (`SceneManager.cs:51-67`). `GetActiveScenes` returns actives in load-order-then-name order (`:107-112`; the sort lives in `ActiveRegistrations`, `:190-196`). `PrimaryActiveScene` / `PrimaryActiveSceneName` expose the lowest-load-order active scene (`:47-49`). Initializes active `GameManager`s once, updates active ones per frame, and shuts down all registered managers once on deactivation, unload, or host shutdown (`:143-190`). `AddManager` rejects duplicate concrete types (`ManagersManager.cs:30-34`).
- **`GameScene`:** Always ensures ≥1 `25 × 19` map (`GameScene.cs:85-89`). Explicit `isRuntimeCreated` tracks runtime spawns (`:153-212`). `FinalizeInitialization()` (alias `resetContextSceneInManagers`) re-points scene references (`:126-137`, `:286-289`).
- **DesktopGL Host (`Engine.Desktop.Host`):** `DesktopLaunchOptions` resolves `--project` / `TESSERACT2D_PROJECT_ROOT` / walk-up `Content/ProjectManifest.db` and `--scene` / `TESSERACT2D_SCENE` (`DesktopLaunchOptions.cs:48-130`). `DesktopGame` loads manifest, mounts `<content>/Bin/Content`, force-loads `GameplayAssemblyName`, runs one priming render to wire `ContentManager`, enables `PlayState`, and mirrors logs to `<project>/Temp/desktop.log` (`DesktopGame.cs:46-162`, `DesktopLogFile.cs:12-80`). Generated projects own `Source/<Name>.Desktop` (`SolutionGenerator.cs:126-190`).
- **Hot Reload Policy:** `NotifyAssemblyReloaded()` sets `HotReloadState.ReloadRequired` without rehydrating live instances; `TryExecuteCommand("scene.reload")` reloads the primary active scene from its recorded path (`GameHost.cs:296-319`).

## Invariants & Gotchas

- Never delete `MockGame` or wire gameplay to it (`Engine/Utilities/MockGame.cs:26-45`).
- `SceneManager` never touches disk; disk loading belongs to `GameHost`.
- `GameManager.IsPersistent` is inert; `AddManager` throws on duplicate types.
- `AssetManager.GetContentRelativePath` omits `Content/Assets` while `GetAbsolutePhysicalPath` prepends `<BinPath>/Content/Assets` (`AssetManager.cs:92-123`).
- Mobile/Web/Multiplatform hosts are stubs/templates; DesktopGL is the sole maintained standalone host.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [01-architecture.md](01-architecture.md) · [02-ecs.md](02-ecs.md) · [03-projects-and-serialization.md](03-projects-and-serialization.md) · [09-build-and-content.md](09-build-and-content.md) · [10-known-issues.md](10-known-issues.md) · [archive/15-beta-todo.md](archive/15-beta-todo.md) · [archive/14-alpha-todo.md](archive/14-alpha-todo.md)