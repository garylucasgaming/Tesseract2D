# 02 — ECS Core

**Status:** `Working` (object model, queries, built-in systems, cache reconciliation, scene finalization, late-spawn/multi-collider physics init, PPM sync) · `Partial` (lifecycle edge cases, collision callback API — BF8 landed the typed `CollisionContact` overloads (`Engine/ECS/CollisionContact.cs`), but tilemap contacts have no fixture `Tag`, so `otherCollider` is null there and the callback surface stays Partial).

## 1. Object Model & Scene Cascade

- **Ownership (`Engine/ECS/`):** `GameScene` (`GameScene.cs:21`) owns `EntityManager Entities`, `SystemsManager Systems`, `ManagersManager Managers`, `PhysicsManager Physics`, `DatabaseManager Database`, `BindingList<Map> SceneMaps`, and root `GameObject`s (`GameObject.cs:12`). Every `GameObject` holds `ContextScene` (`GameObject.cs:45`). `GameSpace` (`GameSpace.cs:23-27`) is host-owned since BF5 — `GameHost` owns the instance and `RefreshPrimaryScene()` assigns `ActiveScene` to mirror `Scenes.PrimaryActiveScene` (`GameHost.cs:774-777`); `internal set`, so don't set it yourself.
- **Construction & Finalization:** `GameScene()` creates managers and guarantees ≥1 `Map(25, 19)` (`GameScene.cs:74-90`). `InitializeManagers()` is idempotent and calls `FinalizeInitialization()` (`:105-137`, alias `resetContextSceneInManagers()` at `:286-289`), which rebinds `ContextScene` on all managers and rebuilds `SystemsManager` warm caches (`SystemsManager.cs:237-279`, via `SetContextScene`/`RebuildCaches`). `SceneSerializer.LoadScene` calls `FinalizeInitialization()` before returning (`SceneSerializer.cs:499`).
- **Registration & Hierarchy:** `GameScene.Spawn` / `AddGameObject` → `EntityManager.AddEntity` (`EntityManager.cs:35-61`), which auto-adds `TransformComponent` if missing (`:49-53`), registers components in exact-type buckets (`:57-60`), and fires `OnEntityCreated` → `SystemsManager.OnEntityChanged`. `GameObject.AddChild` delegates to `SetParent` (`GameObject.cs:99-110, 170-206`), automatically registering unregistered children in `ContextScene`.
- **Destruction:** `GameObject.Destroy()` (`GameObject.cs:382-422`) is a recursive, Unity-style teardown: an `_isDestroyed` re-entrancy guard protects against double-destroy and re-entrant `OnDestroy` callbacks; it evicts the node from system warm caches (`OnEntityDestroyed`), resets script `hasStarted`, fires `OnDestroy` on each component while hierarchy links are still valid (`GameComponent.cs:75-77`), recursively destroys children over a child-list snapshot, unlinks from the parent, and deregisters each node from `EntityManager` via `Entities.RemoveEntity`.

## 2. Component & Script Lifecycle

- **`GameComponent` (`Engine/ECS/GameComponent.cs:13-77`):** `isEnabled` defaults to `false` on the class, but both `AddComponent<T>()` and `AddComponent(GameComponent)` register the component and set `isEnabled = true` (`GameObject.cs:213-250`). Toggling `isEnabled` fires `OnEnabled()`/`OnDisabled()` (`GameComponent.cs:55-62`). `RemoveComponent<T>()` and the non-generic `RemoveComponent(GameComponent)` both throw on `TransformComponent` and share the `DetachComponent` helper (`GameObject.cs:343-349`), so both clear `gameObject = null`, disable, and unhook symmetrically (BF6).
- **`ScriptComponent` (`Engine/ECS/Components/ScriptComponent.cs:11-33`):** Declares `Start()`, `Update()`, `OnEnable()`, `OnDisable()` (note: no `d`), driven by `ScriptComponentSystem` (`ScriptComponentSystem.cs:45-56`). Toggling `GameObject.isActive` fires script `OnEnable`/`OnDisable` and resets `hasStarted` on disable (`GameObject.cs:341-353`). **Do not merge** `GameComponent` and `ScriptComponent` lifecycles.

## 3. Query API & Cache Reconciliation

- **API (`Engine/ECS/Query.cs:9-118`):** `Query.Has<T>()` (polymorphic via `IsAssignableFrom`, `Query.cs:57`), `Query.Not<T>()`, `Query.Or(...)`, `Query.And(...)`, plus fluent `.And<T>()`, `.Not<T>()`, `.Or<T>()`. Note: `GameObject.HasComponent<T>()` (`GameObject.cs:272-281`) and `EntityManager` buckets are **exact-type** (`Engine.Tests/QueryTests.cs:9`).
- **Evaluation:** `EntityManager.GetQuery` (`EntityManager.cs:214-312`) resolves `Has<T>` and `And-of-Has` from `_componentTypeBuckets` (A17 planner) and falls back to scanning for `Or`/`Not`.
- **Warm Caches:** `SystemsManager.AddSystem` (`SystemsManager.cs:197-233`) populates a per-system `HashSet<GameObject>`. `SystemsManager.OnEntityChanged` (`:476-514`) reconciles from `entity.isActive && RequiredComponents.IsMatched(entity)` (ignoring `GameComponent.isEnabled`) and fires `EntityUpdate` only on non-match → match transitions.

## 4. Systems, Policies & Built-in Order

`GameSystem` (`Engine/ECS/GameSystem.cs:14-43`): `IsEnabled = true`, `UsedInEditor = false`, `UpdatePolicy = FrameUpdate`.

| Policy (`SystemUpdatePolicy.cs:9-18`) | Driver & Semantics |
|---|---|
| `FrameUpdate` | `SystemsManager.Update(dt)` — default variable frame delta |
| `TickUpdate` | `SystemsManager.TickUpdate(dt)` — fixed host tick (`1/60s` in editor) |
| `FixedUpdate` | `SystemsManager.Update(dt)` — custom `UpdateInterval` accumulator, capped at 8 ticks/frame while preserving sub-interval remainder (`SystemsManager.cs:283-326`) |
| `EntityUpdate` | `SystemsManager.OnEntityChanged` — reactive on non-match → match (delta = recorded last-frame delta when none is passed, `SystemsManager.cs:510`) |
| `Manual` | `TriggerManualSystem<T>()` only (`SystemsManager.cs:446-453`) |

**Built-in registration order (`SystemsManager.cs:73-194`, no priority field, duplicate concrete types rejected; the list below reflects the original Alpha built-ins — later additions such as `PlayerControllerSystem`, `CharacterControllerSystem`, `AnimTreeSystem`, `TileMapColliderSystem`, `TimelineSystem`, and `GraphSystem` are registered in the same ctor between the entries shown):**
1. `TransformSystem` (`Has<TransformComponent>`, `UsedInEditor = true`)
2. `InputActionSystem` (`Has<InputActionComponent>`, `UsedInEditor = true`, fires only when `Context.PlayState == true`)
3. `AudioSystem` (`Has<AudioComponent>`, `UsedInEditor = false`, `IDisposable`, ticks stop/preview in `Render`)
4. `CameraSystem` (`Has<GameCameraComponent>().And<TransformComponent>()`, `UsedInEditor = false`, drives `GameScene.ActiveCamera`/`HasActiveCamera`)
5. `AnimationSystem` (`Has<AnimationComponent>`, `UsedInEditor = false`, pushes `OverrideTexture`/`OverrideSourceRectangle` onto `SpriteComponent`)
6. `SpriteRenderSystem` (`Has<SpriteComponent>().And<TransformComponent>().Not<UIElementComponent>()`, `UsedInEditor = true`, draws `Override* ?? Authored*`; `UICanvasComponent.cs:186-229` honors the same overrides)
7. `PhysicsSystem` (`TickUpdate`, `UsedInEditor = false`)
8. `KinematicPathfindingSystem` (`FrameUpdate`, `UsedInEditor = false`, moves `TransformComponent` directly — see §7)
9. `PhysicsPathfindingSystem` (`FrameUpdate`, `UsedInEditor = false`, steers Aether body velocity — see §7)
10. `ScriptComponentSystem` (`FrameUpdate`, `UsedInEditor = false`)
11. `UIRenderSystem` (`UsedInEditor = true`)
12. `UILayoutSystem` (`UsedInEditor = true`)
13. `UIInputSystem` (`UsedInEditor = true`, takes `InputManager`, `Camera2D`, `Viewport`)

`SystemsManager.ShutdownAll()` (`SystemsManager.cs:426-441`) disposes `IDisposable` systems and clears caches (called by `SceneManager.ShutdownSceneManagers`); reload the scene to re-arm.

## 5. Managers, Physics & Frame Order

- **Managers (`ManagersManager.cs:10-65`):** Scene-local `GameManager` registry (`Initialize`/`Update`/`Shutdown` driven by host `SceneManager`); rejects duplicate concrete types; `GetManager<T>()` is polymorphic; `IsPersistent` is inert.
- **Physics (`PhysicsManager.cs:17-94`, `PhysicsSystem.cs:30-173`):** `PhysicsManager.PhysicsSpace` is the Aether `World` (`PixelsPerMeter = 64`). Query requires `PhysicsBodyComponent` + `TransformComponent` + (`Box` | `Circle` | `Polygon`) `ColliderComponent`. `InitializeEntity` creates the body once at `WorldPosition / PPM` and initializes colliders once (including late spawns). Before `Step`, changed transforms push to body (`SetTransform` with `1e-6` pos² / `1e-4` rot epsilons); after `Step`, dynamic/kinematic bodies write pose back to `TransformComponent`. `ColliderComponent.Offset` is applied at shape construction — all three `CreateShape` overrides translate geometry by `Offset / PPM` (pixels relative to the transform origin; `BoxColliderComponent.cs:22-36`, `CircleColliderComponent.cs:20-31`, `PolygonColliderComponent.cs:25-34`). Collision callbacks come in both payloads: the legacy `Action<GameObject>` owner-only delegates and the BF8 `Action<CollisionContact>` overloads (`ColliderComponent.cs:117-128`; readonly struct in `Engine/ECS/CollisionContact.cs`) — tilemap contacts have no fixture `Tag`, so `otherCollider` is null there (fixture/body stay populated).
- **Frame Sequence (`GameHost.cs:348-380`):** `Input` → active `GameManager.Update` → `TickUpdate` (physics) → `GameScene.Update` (`FrameUpdate`/`FixedUpdate`) → `GameScene.Render` (tilemaps via `TileMapRenderSystem`) → `SystemsManager.Render` (sprites/UI) → host overlays/gizmos.

## 6. Component Authoring Conventions & Gotchas

- Derive from `GameComponent` with a **public parameterless constructor**.
- Public instance fields and read/write properties serialize; `gameObject`/`Parent` are skipped. `[Ignore]` (matched via `typeof(IgnoreAttribute)` first, with a name-string fallback for collectible-ALC types, `ComponentSerializer.cs:28-46`) omits from YAML; `[Browsable(false)]` hides members from editors' property grids; `[DatabaseIgnore]` hides properties from editors' database grids.
- `TransformComponent` cannot be removed (`GameObject.cs:307-329`); `GameComponent.Parent` is getter-only (`GameComponent.cs:25-39`) — `GameObject.SetParent` is the single entry point.

## 7. Pathfinding (A* over the Tilemap)

Landed 2026-12-08. Three layers:

- **`Engine/Gameplay/Pathfinding/`** — `AStarPathfinder` is pure and map-agnostic (binary min-heap, flat `int[]` cost arrays, Manhattan/octile heuristics, corner-cut prevention, 4096-node budget → `Failed`, flag-gated Bresenham LOS smoothing; `FindNearestWalkableCell` ring search resolves blocked goals/starts). `NavigationGrid` is the only tilemap-coupled layer: a `bool[,]` walkability snapshot built from `Map.IsCellColliderSolid` (empty → walkable, `hasCollider` → blocked, unresolved data → walkable), with `WorldToCell`/`CellToWorld` delegated to `MapGridMath` (map-relative, per-`MapGridType` — isometric/dual-grid come free; DualGrid projection is forced to Square because its display lattice is offset from the walkable logical cells).
- **`PathfinderComponent`** (`Engine/ECS/Components/`) — request API (`RequestPath(Vector2)` bumps an internal id; `ClearTarget()` cancels in-flight), live-readable agent settings (`MoveSpeed = 100f` px/s read every frame, `MovementMode {Auto, Kinematic, PhysicsBody}`, `AllowDiagonals`, `StoppingDistance = 4f`, `PathSmoothing = true`, `AllowAgentOverlap = true`), system-owned read-only state (`State`, `CurrentPath` world-space waypoints, `PathCompleted` event). Settings serialize via reflection; runtime state is getter-only and auto-skipped by `ComponentSerializer`.
- **Systems** (`SystemsManager.cs:155,158`, both `FrameUpdate`, `UsedInEditor = false`): `KinematicPathfindingSystem` writes `TransformComponent.WorldPosition` at `MoveSpeed * dt` (entities moved this way must not have Dynamic/Kinematic Aether bodies — `PhysicsSystem` post-step would overwrite them); `PhysicsPathfindingSystem` steers `body.LinearVelocity` toward the next waypoint at `MoveSpeed / 64` m/s per frame (velocity persists across physics sub-steps; steering leads the next `Step` by one frame), physics owns position. Registration between `PhysicsSystem` and `ScriptComponentSystem` gives the "request in frame N, enacted frame N+1" contract.

Caching: `Map.Version` (`Map.cs:501`) bumps on every grid/data/tile-size mutation; the systems rebuild the `NavigationGrid` snapshot only when it changes. `AllowAgentOverlap = false` builds a per-frame overlay of other pathfinders' cells passed as `AStarOptions.ExtraBlockedCells` — traversal AND smoothing respect it, but the goal cell stays enterable; there are no cell reservations (simultaneous movers may touch for a frame). Deliberately out of v1: multi-map/z-level pathfinding, real avoidance (reservations/steering), physics acceleration curves, and editor debug draw of `CurrentPath` (no debug-draw hook exists in the engine yet).

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [01-architecture.md](01-architecture.md) · [04-databases.md](04-databases.md) · [05-runtime.md](05-runtime.md) · [06-authoring-guide.md](06-authoring-guide.md) · [10-known-issues.md](10-known-issues.md) · [archive/15-beta-todo.md](archive/15-beta-todo.md) · [archive/14-alpha-todo.md](archive/14-alpha-todo.md)