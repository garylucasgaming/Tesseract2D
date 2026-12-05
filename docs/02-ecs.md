# 02 — ECS Core

**Status:** `Working` (object model, queries, built-in systems, cache reconciliation, scene finalization, late-spawn/multi-collider physics init, PPM sync) · `Partial` (lifecycle edge cases, collision callback API).

## 1. Object Model & Scene Cascade

- **Ownership (`Engine/ECS/`):** `GameScene` (`GameScene.cs:21`) owns `EntityManager Entities`, `SystemsManager Systems`, `ManagersManager Managers`, `PhysicsManager Physics`, `DatabaseManager Database`, `BindingList<Map> SceneMaps`, and root `GameObject`s (`GameObject.cs:12`). Every `GameObject` holds `ContextScene` (`GameObject.cs:45`). `GameSpace` (`GameSpace.cs:23-27`) is an unused DTO—never use it for `ActiveScene`.
- **Construction & Finalization:** `GameScene()` creates managers and guarantees ≥1 `Map(25, 19)` (`GameScene.cs:74-90`). `InitializeManagers()` is idempotent and calls `FinalizeInitialization()` (`:105-137`, alias `resetContextSceneInManagers()` at `:286-289`), which rebinds `ContextScene` on all managers and rebuilds `SystemsManager` warm caches (`SystemsManager.cs:160-176`). `SceneSerializer.LoadScene` calls `FinalizeInitialization()` before returning (`SceneSerializer.cs:337`).
- **Registration & Hierarchy:** `GameScene.Spawn` / `AddGameObject` → `EntityManager.AddEntity` (`EntityManager.cs:35-61`), which auto-adds `TransformComponent` if missing (`:49-53`), registers components in exact-type buckets (`:57-60`), and fires `OnEntityCreated` → `SystemsManager.OnEntityChanged`. `GameObject.AddChild` delegates to `SetParent` (`GameObject.cs:99-110, 170-206`), automatically registering unregistered children in `ContextScene`.
- **Destruction:** `GameObject.Destroy()` (`GameObject.cs:370-401`) evicts from system caches, resets script `hasStarted`, unlinks hierarchy, and unregisters from `EntityManager`. No `OnDestroy` hook exists.

## 2. Component & Script Lifecycle

- **`GameComponent` (`Engine/ECS/GameComponent.cs:13-77`):** `isEnabled` defaults to `false` on the class, but both `AddComponent<T>()` and `AddComponent(GameComponent)` register the component and set `isEnabled = true` (`GameObject.cs:213-250`). Toggling `isEnabled` fires `OnEnabled()`/`OnDisabled()` (`GameComponent.cs:55-62`). `RemoveComponent<T>()` sets `gameObject = null` and disables; non-generic `RemoveComponent(Type)` (`:326-337`) skips disabling.
- **`ScriptComponent` (`Engine/ECS/Components/ScriptComponent.cs:11-33`):** Declares `Start()`, `Update()`, `OnEnable()`, `OnDisable()` (note: no `d`), driven by `ScriptComponentSystem` (`ScriptComponentSystem.cs:45-56`). Toggling `GameObject.isActive` fires script `OnEnable`/`OnDisable` and resets `hasStarted` on disable (`GameObject.cs:341-353`). **Do not merge** `GameComponent` and `ScriptComponent` lifecycles.

## 3. Query API & Cache Reconciliation

- **API (`Engine/ECS/Query.cs:9-118`):** `Query.Has<T>()` (polymorphic via `IsAssignableFrom`), `Query.Not<T>()`, `Query.Or(...)`, `Query.And(...)`, plus fluent `.And<T>()`, `.Not<T>()`, `.Or<T>()`. Note: `GameObject.HasComponent<T>()` (`GameObject.cs:272-281`) and `EntityManager` buckets are **exact-type** (`Engine.Tests/QueryTests.cs:9`).
- **Evaluation:** `EntityManager.GetQuery` (`EntityManager.cs:214-312`) resolves `Has<T>` and `And-of-Has` from `_componentTypeBuckets` (A17 planner) and falls back to scanning for `Or`/`Not`.
- **Warm Caches:** `SystemsManager.AddSystem` (`SystemsManager.cs:120-152`) populates a per-system `HashSet<GameObject>`. `SystemsManager.OnEntityChanged` (`:368-409`) reconciles from `entity.isActive && RequiredComponents.IsMatched(entity)` (ignoring `GameComponent.isEnabled`) and fires `EntityUpdate` only on non-match → match transitions.

## 4. Systems, Policies & Built-in Order

`GameSystem` (`Engine/ECS/GameSystem.cs:14-43`): `IsEnabled = true`, `UsedInEditor = false`, `UpdatePolicy = FrameUpdate`.

| Policy (`SystemUpdatePolicy.cs:9-18`) | Driver & Semantics |
|---|---|
| `FrameUpdate` | `SystemsManager.Update(dt)` — default variable frame delta |
| `TickUpdate` | `SystemsManager.TickUpdate(dt)` — fixed host tick (`1/60s` in editor) |
| `FixedUpdate` | `SystemsManager.Update(dt)` — custom `UpdateInterval` accumulator, capped at 8 ticks/frame while preserving sub-interval remainder (`SystemsManager.cs:196-249`) |
| `EntityUpdate` | `SystemsManager.OnEntityChanged` — reactive on non-match → match (`deltaTime = 0`) |
| `Manual` | `TriggerManualSystem<T>()` only (`SystemsManager.cs:338-348`) |

**Built-in registration order (`SystemsManager.cs:49-117`, no priority field, duplicate concrete types rejected):**
1. `TransformSystem` (`Has<TransformComponent>`, `UsedInEditor = true`)
2. `InputActionSystem` (`Has<InputActionComponent>`, `UsedInEditor = true`, fires only when `Context.PlayState == true`)
3. `AudioSystem` (`Has<AudioComponent>`, `UsedInEditor = false`, `IDisposable`, ticks stop/preview in `Render`)
4. `CameraSystem` (`Has<GameCameraComponent>().And<TransformComponent>()`, `UsedInEditor = false`, drives `GameScene.ActiveCamera`/`HasActiveCamera`)
5. `AnimationSystem` (`Has<AnimationComponent>`, `UsedInEditor = false`, pushes `OverrideTexture`/`OverrideSourceRectangle` onto `SpriteComponent`)
6. `SpriteRenderSystem` (`Has<SpriteComponent>().And<TransformComponent>().Not<UIElementComponent>()`, `UsedInEditor = true`, draws `Override* ?? Authored*`; `UICanvasComponent.cs:186-229` honors the same overrides)
7. `PhysicsSystem` (`TickUpdate`, `UsedInEditor = false`)
8. `ScriptComponentSystem` (`FrameUpdate`, `UsedInEditor = false`)
9. `UIRenderSystem` (`UsedInEditor = true`)
10. `UILayoutSystem` (`UsedInEditor = true`)
11. `UIInputSystem` (`UsedInEditor = true`, takes `InputManager`, `Camera2D`, `Viewport`)

`SystemsManager.ShutdownAll()` (`SystemsManager.cs:318-336`) disposes `IDisposable` systems and clears caches (called by `SceneManager.ShutdownSceneManagers`); reload the scene to re-arm.

## 5. Managers, Physics & Frame Order

- **Managers (`ManagersManager.cs:10-65`):** Scene-local `GameManager` registry (`Initialize`/`Update`/`Shutdown` driven by host `SceneManager`); rejects duplicate concrete types; `GetManager<T>()` is polymorphic; `IsPersistent` is inert.
- **Physics (`PhysicsManager.cs:17-94`, `PhysicsSystem.cs:30-173`):** `PhysicsManager.PhysicsSpace` is the Aether `World` (`PixelsPerMeter = 64`). Query requires `PhysicsBodyComponent` + `TransformComponent` + (`Box` | `Circle` | `Polygon`) `ColliderComponent`. `InitializeEntity` creates the body once at `WorldPosition / PPM` and initializes colliders once (including late spawns). Before `Step`, changed transforms push to body (`SetTransform` with `1e-6` pos² / `1e-4` rot epsilons); after `Step`, dynamic/kinematic bodies write pose back to `TransformComponent`. `ColliderComponent.Offset` is unused; collision delegates (`Action<GameObject>`) pass the owner only.
- **Frame Sequence (`GameHost.cs:297-325`, `MGWindowControl.cs:74-169`):** `Input` → active `GameManager.Update` → `TickUpdate` (physics) → `GameScene.Update` (`FrameUpdate`/`FixedUpdate`) → `GameScene.Render` (tilemaps via `TileMapRenderSystem`) → `SystemsManager.Render` (sprites/UI) → host overlays/gizmos.

## 6. Component Authoring Conventions & Gotchas

- Derive from `GameComponent` with a **public parameterless constructor**.
- Public instance fields and read/write properties serialize; `gameObject`/`Parent` are skipped. `[Ignore]` (matched by attribute name string `"IgnoreAttribute"`, `ComponentSerializer.cs:17-27`) omits from YAML; `[Browsable(false)]` hides from WinForms inspector; `[DatabaseIgnore]` hides from `DatabaseViewer`.
- `TransformComponent` cannot be removed (`GameObject.cs:307-329`); `GameComponent.Parent` setter is a no-op (`GameComponent.cs:39-41`).

## See also

[01-architecture.md](01-architecture.md) · [04-databases.md](04-databases.md) · [05-runtime.md](05-runtime.md) · [06-authoring-guide.md](06-authoring-guide.md) · [10-known-issues.md](10-known-issues.md) · [archive/14-alpha-todo.md](archive/14-alpha-todo.md)