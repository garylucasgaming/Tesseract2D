# 13 — Refactor Backlog

**Status:** Unscheduled inventory (`S` < 1h, `M` hours, `L` day+). AX4 query planner landed as **A17** (accepted 2026-12-04) in [archive/14-alpha-todo.md](archive/14-alpha-todo.md). WinForms is frozen—carry forward requirements, never WinForms code.

## 1. Script-Loading Requirements for React Host

- Single collectible `AssemblyLoadContext` + `TypeResolver.SetPreferredAssembly`; no default-context byte reloads (`Editor/Utilities/ScriptAssenblyManager.cs:23-80`).
- Canonical paths from `ProjectPaths` + manifest overrides (`Engine/Runtime/ProjectPaths.cs:12-43`, `EngineContext.cs:83-86`).
- Single gameplay type provider; assembly reload sets `ReloadRequired` and requires `scene.reload` rather than rehydrating live instances (`GameHost.cs:249-288`).
- Inject `IEngineContext`/`SessionGlobals`; avoid static globals.

## 2. Engine, Serialization & Physics Backlog

| Area | Item | Anchor | Effort |
|---|---|---|---|
| TypeResolver | Scope `FindType` to injected assembly provider instead of `AppDomain` scan on miss | `Engine/Utilities/TypeResolver.cs:27-108` | Med/M |
| ECS | Normalize `isEnabled` on non-generic `RemoveComponent`; decide `EntityUpdate` `deltaTime = 0` | `GameObject.cs:305-337`; `SystemsManager.cs:283` | Low/S |
| Serialization | Decide hardcoded 7-system exclusion; add version-migration hook; build manifest UI in React | `SceneSerializer.cs:112-121`; `SerializationVersion.cs:12-22`; `ProjectManifest.cs:42-118` | Med/M |
| Content | Decide whether `*.database` joins `DynamicBuilder` copy wildcards (validate against dev-branch pipeline) | `Engine.Content/Builder/DynamicBuilder.cs:43-55` | Low/S |
| Physics API | Extend collision callbacks (`Action<GameObject>`) to expose other collider/body and contact payload | `Engine/ECS/ColliderComponent.cs:98-101, 138-159` | Decision/M |

## 3. ECS / Performance Backlog (Profile Before Acting)

*Already sound (do not touch first):* incremental warm caches (`SystemsManager.cs:122-150`), capped fixed-step catch-up (`:171-193`), `TypeResolver` hit cache (`TypeResolver.cs:10-25`), `GameEvent` delegate cache (`GameEvent.cs:26-44`).

| Area | Bottleneck & Fix | Anchor | Risk/Effort |
|---|---|---|---|
| EntityManager | Replace `List<GameObject>` component buckets with `HashSet` + reverse index for O(1) destroy; coalesce duplicate spawn reconciliation | `EntityManager.cs:43-61, 98-102, 195-206` | Med/M |
| Hierarchy | Use `HashSet` for `AddChild`/`SetParent` membership checks | `GameObject.cs:99-124, 170-206` | Low/S |
| SpriteRenderSystem | Fix O(n²) `List.Contains` hooking, unhook on destroy, cache draw data/origins | `SpriteRenderSystem.cs:28, 47-59, 73-138` | High/M |
| TransformSystem | Add dirty version counter and cache child lists to avoid full tree walk/allocations every frame | `TransformSystem.cs:28-153`; `GameObject.cs:126-153` | High/L |
| Script / Physics | Cache `GameObject → ScriptComponent` and body/transform pairs; gate per-contact `Log.Info` | `ScriptComponentSystem.cs:31-56`; `PhysicsSystem.cs:119-173` | Low–Med/S–M |
| UI & Frame Loop | Add UI hierarchy version counter; stop per-frame `LoadSprites` and `RenderUI` canvas rebuilds | `UIRenderSystem.cs:57-247`; `UIInputSystem.cs:48-126`; `SystemsManager.cs:211-242` | Med/S–M |
| Lifetime & Editor | Unhook component events on destroy; cache editor overlay entity view | `GameObject.cs:370-401`; `PhysicsBodyComponent.cs:84-93`; `EditorRenderService.cs:26-31` | Low–Med/S–M |
| Serialization | Cache per-`Type` reflection metadata; use dictionary for `$ref` lookup; bypass `AddComponent` enable hooks during load; use registry flag instead of 7 `typeof` checks on save | `ComponentSerializer.cs:17-199`; `SceneSerializer.cs:107-130, 312-330`; `GameObjectSerializer.cs:50-75` | Low–High/S–M |

## 4. Constraints & Verification

- Use scratch copies of `D:\GameDevelopment\TestFolderEngine\TestProject\` for destructive round-trip checks; never use `SavedGameProjectData/Content/Scenes/HierarchyTest.scene` (stale JSON)—use `Engine.Tests/TestContent/Fonts/`.
- After serializer/DTO changes: run `./scripts/build.ps1`, Markdown link checks, and scratch saved-scene round-trips.
- Do not delete/wire `MockGame`, do not touch `.mgcb` without dev-branch validation, and do not add features to WinForms.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [08-react-editor-boundary.md](08-react-editor-boundary.md) · [archive/14-alpha-todo.md](archive/14-alpha-todo.md)