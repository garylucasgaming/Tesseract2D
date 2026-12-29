# 10 — Known Issues

See [Status & Scope](00-status-and-scope.md) for supported features and platforms. This page tracks defects, limitations and fixes that affect how projects are authored or run.

## Open bugs

### Saving or playing after a scene load skipped components

If a scene opens with **“Skipped component:”** warnings, saving can overwrite the scene with those components missing. **Play also saves the scene.** Restore the missing types and reload from disk before saving or playing.

The script rebuild path checks `HasUnresolvedComponentRecoveries`, but ordinary Save and Play do not. The recovery backup protects the previous file; it does not reconstruct missing components in the new save. See `Editor.Backend/Scenes/EditorSceneSession.cs:579,590-606,899-904,956-968` and `Editor.Backend/Scripts/GameplayScriptService.cs:261`.

## Known limitations

| Area | Issue & Rule | Anchor |
|---|---|---|
| **ECS lifecycle** | Components use `OnEnabled`/`OnDisabled`; scripts use `OnEnable`/`OnDisable`. Override the hooks for the correct type. | `Engine/ECS/GameComponent.cs:54-71`; `Engine/ECS/Components/ScriptComponent.cs:48-52,91-98` |
| **Queries** | `Has<T>` predicates use assignability, while component buckets use exact types. `Or` and `Not` still scan entities. | `Engine/ECS/Query.cs:57`; `Engine/ECS/Managers/EntityManager.cs:231,360-380` |
| **Physics** | Physics runs in play mode. `CollisionContact.otherCollider` can be null for fixtures without a collider tag, including tilemap contacts. | `Engine/ECS/Systems/PhysicsSystem.cs:76`; `Engine/ECS/CollisionContact.cs:36` |
| **Runtime** | `GameManager.IsPersistent` does not preserve managers across scene changes. | `Engine/Runtime/GameManager.cs:15` |
| **Serialization** | Unsupported public member values are skipped with a warning. Map and tileset rule serializers ignore fields. Scene export relies on a manually maintained list of built-in systems to exclude. | `Engine/Serialization/ComponentSerializer.cs:161,177`; `Engine/Serialization/TileMapSerializer.cs:94`; `Engine/Serialization/TileRulesetSerializer.cs:98`; `Engine/Serialization/SceneSerializer.cs:82-100,172` |
| **Databases** | `[DatabaseIgnore]` controls grid visibility, not persistence. | `Engine/Collections/DatabaseIgnoreAttribute.cs:10-13` |
| **GameEvent** | Targets must be public, parameterless `void` methods. Missing components and invalid methods produce warnings and skip dispatch. | `Engine/Runtime/GameEvent.cs:63-80` |
| **Editor windows** | DOM `z-index` cannot put HTML over the native viewport or native tool windows. Window geometry persists, but relative stacking order does not. | [Editor boundary](08-react-editor-boundary.md) |
| **AI bridge** | The local named pipe does not authenticate clients. `T2D_AI_PIPE` changes the default name; `T2D_DISABLE_AI_BRIDGE=1` disables the bridge. | `Editor.Backend/Ai/AiCommandHost.cs:22-34,66-69,107-112` |
| **Android** | The Android host extracts a bundled project and loads `Engine.Gameplay`. An APK build alone does not establish that the selected project's scripts run on-device. | `Engine.Android/AndroidHostGame.cs:50-67`; `Editor.Backend/Builds/ProjectBuildService.cs:246-259` |
| **Asset eviction** | Scene-boundary eviction scans `LoadedAssets.Keys` case-insensitively. Removing the scan depends on MonoGame exposing compatible key normalization or eviction without taking over disposal. | `Engine/Runtime/TrackedContentManager.cs:181-203`; [Beta backlog](archive/15-beta-todo.md) |

## Fix awaiting packaged verification

**DesktopGL lighting:** Switching render targets could discard the scene before lighting composited over it, leaving the world black while UI remained visible. `LightingSystem` now sets `PreserveContents` and skips the pass when no lights are enabled (`Engine/ECS/Systems/LightingSystem.cs:399,424-435`). Regression tests cover compositing, static light reuse and disabled lights (`Engine.Tests/LightingCompositeRenderTests.cs:52,78,142`).

**Remaining check:** Launch a packaged DesktopGL scene with an enabled light. Confirm the world stays visible across frames, then disable the light and check the unlit scene.

## Recently Resolved

- **GameEvent cleanup:** Removing a component or entity clears matching event references. Tests cover child deletion and preserving unrelated targets (`Engine/ECS/GameObject.cs:406`; `Engine/ECS/Managers/EntityManager.cs:164`; `Engine.Tests/GameEventRemovalSweepTests.cs:45,78,111`).
- **Viewport zoom:** The editor camera handles mouse-wheel input and clamps zoom (`Engine.Frontend/Viewport/FrontendGame.cs:284`; `Engine.Frontend/Viewport/ViewportCameraController.cs:61-64`).
- **Asset paths:** `AssetManager` looks up compiled assets under `<BinPath>/Content`. `AssetPathProvider` uses an explicit project override or the active context (`Engine/Utilities/AssetManager.cs:119-128`; `Engine/Utilities/AssetPathProvider.cs:23-35`).
- **ECS & Lifecycle:** Component auto-enable on add, warm-cache reconciliation, capped fixed tick, `AddChild` registration, `FinalizeInitialization()` scene-switch reset, host-driven `GameManager` lifecycle, and per-session `SessionGlobals` (`GameObject.cs:213-250`, `SystemsManager.cs:476-510`, `GameScene.cs:80-137`, `SessionGlobals.cs:11-41`).
- **Physics & Desktop Boot:** Multi-collider per body sync (`PhysicsSystem.cs:75-172`); `Engine.Desktop.Host` manifest/content/gameplay boot + editor `build.run` packaging (`DesktopGame.cs:46-162`).
- **Serialization & Boundary:** Versioned DTOs, unified `TypeResolver` with preferred gameplay assembly, collectible `AssemblyLoadContext` single-source script loading, canonical `ProjectPaths`, and SSR render smoke (`TypeResolver.cs:14-155`, `ProjectPaths.cs:10-43`). `EditorContextManager` was moved to the WinForms editor assembly, and the whole `Editor/` assembly was then removed in BF32 (2026-12-11); the Photino/React host is the sole editor.
- **Content & Databases:** Resolved (BF20/BF40): `DynamicBuilder` now copies `*.database` assets (`RawAssetExtensions.cs:30` includes ".database"; `DynamicBuilder.cs:62-65` emits `IncludeCopy` rules), and cross-database `DatabaseReference` re-wiring landed via `IDatabaseRegistry` + `PendingReferenceRewires` (formerly [archive/15-beta-todo.md](archive/15-beta-todo.md) Phase 10).
- **Projects/Manifest:** Resolved (2026-12-04): Build failed on pre-2c8f83e projects — `ProjectBuildService` now self-heals by generating the missing `Source/<Name>.Desktop` project (`SolutionGenerator.EnsureDesktopProject`, idempotent, sln-appending) instead of failing; platform matching in solution generation is case-insensitive; solution-generation failures at `project.create` are logged as errors (`ProjectBuildService.cs:143-165`; `SolutionGenerator.cs:131-230`; `ProjectService.cs:83-91`).
- **Tool Windows:** Resolved (2026-12-04): tools persisted open by a previous run were seeded into the backend session (`ToolSession.InitializeAsync`) but never got native windows — `ToolWindowManager.OpenAll` had no callers, so a restored tool (e.g. input-actions) reported `isOpen` while owning no window and clicking its chip closed instead of opened. The host now recreates them on the first editor-shell activation (`Program.cs` `RestorePersistedTools`), and input-actions declares a real default geometry + minimum size (`input-actions/tool.json`).
- **Crash Evidence:** Resolved (2026-12-04): the Dec 3-4 silent closes were native WebView2 fail-fasts (0xC000041D/0x80000003 in `EmbeddedBrowserWebView.dll`, WER event 1000) that bypass every managed handler, so no `crash-*.log` was written. The shell now pins a shared `WEBVIEW2_USER_DATA_FOLDER` (one browser process for all Photino windows), routes Chromium crash dumps via `--crash-dumps-dir`, installs a vectored-exception reporter for fail-fast codes, persists editor logs to `%LOCALAPPDATA%\Tesseract2D\logs`, forwards `window.onerror`/`unhandledrejection` through `log.client.append`, wraps every route in an error boundary, and logs the WM_CLOSE shutdown intent (`Engine.Frontend/Diagnostics/`, `Program.cs`, `frontend/src/diagnostics.js`, `App.jsx`); `scripts/enable-crash-dumps.ps1` enables WER LocalDumps for full minidumps.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [01-architecture.md](01-architecture.md) · [archive/14-alpha-todo.md](archive/14-alpha-todo.md) · [archive/11-health-todo.md](archive/11-health-todo.md)
