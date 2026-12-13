# 01 — Architecture

**Status:** `Working` (core library design) · `Partial` (host decoupling) · `Experimental` (KNI hosts, React shell foundation).

## 1. Design Intent & Repository Map

`Engine.Core` (`Engine/`) is a standalone Unity-ergonomic 2D engine library (`Engine/Engine_Manifest.txt:4-7`) consumed by interchangeable front ends and platform hosts. `Tesseract2D.sln` contains 13 projects (`Tesseract2D.sln:6-33`); `Engine.Multiplatform` and `GISM` are outside it.

| Path | Role | Status |
|---|---|---|
| `Engine/` (`Engine.Core`) | ECS, rendering, physics, serialization, databases, UI, runtime/utilities (`net8.0`, MonoGame DesktopGL `3.8.*`) | Working |
| `Engine.Content/` | Content pipeline builder exe + `DynamicBuilder` | Partial |
| `Editor/` (`Engine.Editor`) | Removed 2026-12-11 (BF32 — WinForms editor deleted; templates moved to `Editor.Backend/Templates/`) | Archived ([archive/07-editor-internals.md](archive/07-editor-internals.md)) |
| `Engine.Desktop.Host/` & `Engine.Desktop/` | Reusable DesktopGL shell (`DesktopGame`, `MonoGameFrameRenderer`) + sample CLI wrapper (`Source/<Name>.Desktop` generated per project) | Working / Partial |
| `Editor.Backend/` | Headless editor services, DTOs, compilers, command dispatcher (refs `Engine.Core` + `Engine.Content`) | Partial |
| `Engine.Frontend/` | Photino/React UI + native MonoGame viewport, the sole editor (refs `Editor.Backend` **only** — no `Engine.Core`/`Engine.Content`, `Engine.Frontend.csproj:17-19`) | Experimental / Partial |
| `Engine.Tests/` / `Editor.Backend.Tests/` / `Engine.Frontend.Tests/` | xUnit test suites | Working |
| `Engine.Gameplay/` / `Engine.Ios/` / `Engine.Android/` | Stubs/templates | Stub |
| `Engine.Web/` & `Engine.Multiplatform/` | Isolated KNI/nkast `4.2.9001` experiments (no `Engine.Core` ref) | Experimental |
| `GISM/` & `SavedGameProjectData/` | Abandoned markup (`GISM`) and hardcoded dev sandbox (`AssetPathProvider.cs:20-38`) | Unused / Dev-only |

## 2. Engine / Editor Boundary

- **Hard rule (`Engine.Tests/ArchitectureTests.cs:10-14`):** `Engine.Core` must never declare `EditorContextManager` or reference any `Editor*` assembly. The WinForms `Editor/` assembly was removed 2026-12-11 (BF32); `EditorContextManager` no longer exists in the repo, and engine-to-editor decoupling is enforced by the architecture guard test.
- **Dependency injection in `Engine.Core`:** Prefer injecting `IEngineContext` (`Engine/Runtime/EngineContext.cs:13-93`), `DatabaseManager` (`GameScene.cs:62-83`), `SessionGlobals` (`SessionGlobals.cs:11-41`), `IInputSource`, and `IFrameRenderer`. Static `EngineContext.Current`, `SessionGlobals.Current`, and `Globals.Current` exist only as compatibility shims; their original WinForms callers were removed with the editor (2026-12-11).
- **Frontend isolation:** `Engine.Frontend` communicates with `Editor.Backend` exclusively through typed JSON commands/events (`Editor.Backend` owns all `Engine.Core` objects).

## 3. Layer Responsibilities

| Layer | Owns | Does Not Own |
|---|---|---|
| `Engine.Core` | Simulation, ECS, rendering primitives, physics, serialization, databases, injectable context/session, `GameHost` loop | React UI, project browsing, script compilation, file dialogs |
| `Editor` / `Editor.Backend` | Project/scene/hierarchy/inspector UI or DTOs, script build + hot reload, content build trigger, gizmo input, play/stop | Serialization formats, component behavior, physics; delegates frame loop to `GameHost` |
| Platform Hosts (`Engine.Desktop.Host`, etc.) | MonoGame `Game` lifecycle, graphics device, renderer/input adapters | Scene graph or editor tooling |
| `Engine.Content` | Transforming source assets into MonoGame `.xnb`/copied output | Game logic |

## 4. Conventions & Overloaded Names

- **Unity-like API (`Engine_Manifest.txt:7`):** Do not invent new Unity-style APIs unless `Engine.Core` already provides them. `GameObject` = entity; `gameObject` = component back-ref; `ContextScene` = injected owner scene; `UsedInEditor` = run system when `PlayState == false`.
- **`GameSpace` vs `GameScene`:** `GameSpace` (`Engine/ECS/GameSpace.cs:9-30`) is a host-owned space object; since BF5, `GameHost` owns a `GameSpace` instance (`GameHost.cs:76`) and `RefreshPrimaryScene()` mirrors the primary active scene into its `ActiveScene` (`GameHost.cs:774-777`; `internal set`, `GameSpace.cs:24-27`). `GameScene` (`Engine/ECS/GameScene.cs:21`) is the actual runtime scene.
- **`SceneManager` vs `GameHost`:** `SceneManager` (`Engine/Runtime/SceneManager.cs:15-192`) is an in-memory registry of named, load-ordered active scenes (no disk I/O). `GameHost` (`Engine/Runtime/GameHost.cs:81-293`) owns `SceneSerializer.LoadScene` and activation.
- **`PhysicsManager.PhysicsSpace`:** The Aether Physics2D `World` instance (`Engine/ECS/Managers/PhysicsManager.cs:31, 89`).
- **`UISpace`:** Enum (`Screen` vs `World`) for UI rendering.
- **Lifecycle naming split (by design — do not merge):** `GameComponent.isEnabled` triggers `OnEnabled()`/`OnDisabled()`; `ScriptComponent.IsActive` triggers `OnEnable()`/`OnDisable()` (no `d`).

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [02-ecs.md](02-ecs.md) · [archive/07-editor-internals.md](archive/07-editor-internals.md) · [08-react-editor-boundary.md](08-react-editor-boundary.md) · [10-known-issues.md](10-known-issues.md) · [archive/15-beta-todo.md](archive/15-beta-todo.md) · [archive/14-alpha-todo.md](archive/14-alpha-todo.md)