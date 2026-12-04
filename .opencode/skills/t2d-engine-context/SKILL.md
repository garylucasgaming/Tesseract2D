---
name: Tesseract2D engine context
description: Use before editing Engine/ code, ECS systems, components, or runtime — repo-specific conventions and Working/Partial/Stub status traps
---

# Tesseract2D engine context

Read `docs/00-status-and-scope.md` first only if subsystem status is unclear; open `docs/02-ecs.md` or `docs/05-runtime.md` only when editing that area.

## Naming and lifecycle quirks

- Unity-flavoured names: `GameObject`, `GameComponent`, `gameObject` (lowercase back-reference), `AddComponent<T>`, `GetComponent<T>`.
- `GameComponent.OnEnabled/OnDisabled` and `ScriptComponent.OnEnable/OnDisable` both exist—preserve both spellings.
- "Space" has three meanings: `GameSpace` (project metadata), `PhysicsManager.PhysicsSpace` (Aether `World`), and `UISpace` (Screen/World enum).
- `GameComponent.isEnabled` defaults to `false`, but `AddComponent<T>()` and `AddComponent(GameComponent)` set it to `true` after registration (`Engine/ECS/GameObject.cs:215-225`, `:238-249`).
- Systems run in registration order (no priority field); built-ins are registered in `SystemsManager`'s constructor.

## Runtime & play-mode boundaries

- `GameScene.Update` drives only `Systems.Update`. `GameHost` owns the frame loop, disk loading, and activation over a host-local instance `SceneManager` (`Engine/Runtime/GameHost.cs:81-225`). `SceneManager` is an in-memory registry with no disk-loading methods (`Engine/Runtime/SceneManager.cs:15-192`). `ManagersManager` has no tick, and `IsPersistent` is inert.
- `GameSystem.UsedInEditor` defaults to `false` (Transform runs outside play mode; physics runs only in play mode). Preserve this gating in any new host.
- Keep `TransformComponent` and Aether physics positions separate; sync via `PhysicsManager.PixelsPerMeter` with epsilon guards (`Engine/ECS/Systems/PhysicsSystem.cs:69-164`).

## Verification

Build the affected `.csproj` individually (avoid `dotnet build Tesseract2D.sln` without .NET 9 mobile workloads) and run targeted `Engine.Tests` where applicable.
