# Pathfinding System — Plan (A* over the built-in Tilemap)

Planning document for the engine pathfinding system. This doc records the agreed scope, the decisions locked in during planning, and the phase-by-phase implementation arc. It is a plan, not a status source: subsystem status lives in `docs/00-status-and-scope.md`, and active queue items should be created in `docs/15-beta-todo.md` as phases are picked up.

**Status: LANDED 2026-12-08** — implemented across all four phases (607 tests green in `Engine.Tests`, 41 pathfinding-specific). Landed contracts and the deliberate out-of-v1 list live in `docs/02-ecs.md` §7; queue record in `docs/15-beta-todo.md` (PF1). All pre-refactor `path:line` anchors below were re-verified against the post-tilemap-refactor code before implementation (deviations: `Map.IsCellColliderSolid` and `MapGridMath` conversion helpers already existed and are reused instead of rewritten; `Map.Origin` must be subtracted in world↔cell conversion).

## ⚠️ Gating: blocked by the tilemap refactor

**This plan is gated by `docs/TILEMAP_REFACTOR_PLAN.md` (dual-grid, isometric, layered 2D, z-levels). Nothing in this doc should be implemented until that refactor lands.** Two consequences:

1. **All `path:line` anchors in this doc refer to the pre-refactor tilemap** (`Engine/Gameplay/Map.cs` etc.) and must be re-verified against the refactored tilemap API before implementation starts. Re-skim `TILEMAP_REFACTOR_PLAN.md` first.
2. The plan is deliberately structured so the refactor only touches **one layer**: `AStarPathfinder` stays pure and map-agnostic forever (it only sees a walkable grid + cell math). All tilemap coupling lives in `NavigationGrid`. When isometric/dual-grid/z-level support arrives, swap or subclass `NavigationGrid`'s coordinate mapping (`WorldToCell`/`CellToWorld` become the isometric diamond projection; a z-level becomes one grid per layer with the path targeting a layer index) — the A* core, components, and systems do not change.

Note: the tilemap refactor's decision 7 ("Pathfinding is its own future pass") and decision 8 ("consumers — collision, pathfinding — read tags/data, `Engine.Core` does not interpret them") both anticipate this work.

## Current state (verified anchors, pre-refactor)

- **No pathfinding exists** — repo-wide grep for `Pathfinding|AStar|Navigation|NavGrid` finds only unrelated asset-browser code. Greenfield.
- Grid storage: `int[,] _grid` on `Map` (`Engine/Gameplay/Map.cs:18`), x-major (`Width = GetLength(0)`, `Map.cs:75-84`); tile size in pixels, default 32 (`Map.cs:19,86`).
- A cell is **empty** when its grid value has no entry in `TileProperties` — the render system draws nothing for it (`Engine/Gameplay/TileMapRenderSystem.cs:58-73`). Tiles draw at `x * tileSize, y * tileSize` from a (0,0) map origin with **no world offset/transform** (`TileMapRenderSystem.cs:79`).
- Per-tile data: parallel `DataComponent[,] _tileDataGrid` (`Map.cs:30,69`), resolved through the scene's `TileDatabase` (`Map.cs:271`, `GameScene.cs:74`). `TileDataComponent.hasCollider` (`Engine/ECS/Components/TileDataComponent.cs:47`) is the walkability flag. **No `worldToTile`/`tileToWorld` helper exists anywhere** — one must be written.
- `SetTileData` silently no-ops when `TileDatabase` is null (`Map.cs:264-265`) — tile data can be missing at runtime; pathfinding must degrade gracefully, not throw.
- `Map` has **no dirty/version counter** — edits via `SetGridValue` (`Map.cs:228`) / `Resize` (`Map.cs:202`) are undetectable by a cache; a version int must be added.
- Scene holds the maps: `BindingList<Map> _sceneMaps` + `ActiveMap` (`Engine/ECS/GameScene.cs:39-48`); a default `new Map(25, 19)` exists at construction (`GameScene.cs:98-101`).
- System pattern: `GameSystem` base (`Engine/ECS/GameSystem.cs:14`) with `RequiredComponents` via fluent `Query.Has<T>().And<T>().Not<T>()` (`Engine/ECS/Query.cs:12-17`), `Update(HashSet<GameObject>, float)` (`GameSystem.cs:37`), registration order = execution order, built-ins registered in the `SystemsManager` constructor (`Engine/ECS/Managers/SystemsManager.cs:53+`).
- Component pattern: `GameComponent` subclasses with inspector attributes (`TileDataComponent.cs:18`); one component per exact type (`Dictionary<Type, GameComponent>`, `GameObject.cs:222-234`); enabled filtering is manual per system (`if(!component.isEnabled) continue;`).
- Movement: `TransformComponent` stores pixels (`Engine/ECS/Components/TransformComponent.cs:63,75`, derived `WorldPosition` at `:218`); no velocity field. Physics is Aether 2D in **meters**: `PhysicsSystem` post-step overwrites transforms from physics bodies for Dynamic/Kinematic body types (`Engine/ECS/Systems/PhysicsSystem.cs:159-172`) via `PhysicsManager.PixelsPerMeter = 64` (`Engine/ECS/Managers/PhysicsManager.cs:45`) — 2 tiles per meter at defaults. Kinematic transform writes and dynamic physics bodies therefore fight over `TransformComponent`.
- `GameScene.Update` drives only `Systems.Update` (`GameScene.cs:281-283`); play-mode/editor gating is `GameSystem.UsedInEditor` (`GameSystem.cs:18`).

## Decisions locked in during planning

1. **Algorithm: A*.** Alternatives (JPS, flow fields, navmesh) solve problems the engine doesn't have yet; the tilemap + `hasCollider` flags are an ideal A* grid. The `NavigationGrid`/`AStarPathfinder` split keeps a JPS drop-in replacement possible later.
2. **One component, two systems.** `PathfinderComponent` holds request + agent settings + state. The kinematic/physics split is two systems (different required components and update semantics), but shared path-building logic lives once in `PathfindingSystemBase`. No second *component*: the physics side is detected via the existing `PhysicsBodyComponent`.
3. **Movement mode:** `PathMovementMode { Auto, Kinematic, PhysicsBody }` on the component. `Auto` (default) infers from `PhysicsBodyComponent` presence; explicit modes are overrides. `PhysicsBody` with no body → `State = Failed` + event, no silent fallback.
4. **Kinematic = v1 movement contract.** The kinematic system writes `TransformComponent.WorldPosition` directly; entities moved this way must not have dynamic physics bodies (they would be overwritten by `PhysicsSystem` post-step sync). The physics system steers the Aether body's linear velocity toward the next waypoint; physics owns position. Documented as an incompatible-combination rule.
5. **`MoveSpeed` lives on the component, default `100f` px/s** (arbitrary-but-sane so unconfigured components work), read **every frame, not once at path start** — scripts can drive it live (walk/run state machines) without re-pathing. Physics mode converts to m/s via `PixelsPerMeter`.
6. **Walkability rule (simple, no new tile flags):** empty cell → walkable; tile with resolved data and `hasCollider == true` → blocked; tile with unresolvable data → walkable (graceful degrade). `TileDataComponent` is **not modified** by this work — which also avoids file collisions with the in-flight tilemap refactor. Fine-grained flags (e.g. `isWalkable`, collider-vs-pathfinding separation) were discussed and rejected for now.
7. **Diagonals:** 8-neighbor optional via `AllowDiagonals = true` default, with corner-cutting prevention — a diagonal move requires *both* adjacent orthogonal cells walkable.
8. **Agent overlap:** allowed by default; `AllowAgentOverlap = true` on the component. When `false`, the system builds a per-frame dynamic overlay of cells occupied by other `PathfinderComponent` entities and treats them as blocked for this agent's query. Honest caveats documented: no cell reservations (simultaneous movers can still touch for a frame), and an agent standing on the goal makes it unreachable (nearest-walkable fallback applies). Real avoidance (steering / reservation tables) is explicitly out of scope.
9. **Multiple maps:** v1 targets `ActiveMap` only. Layered/z-level compositing is deferred to the tilemap refactor follow-up via the `NavigationGrid` seam.
10. **Failure model:** node-budget cap (default ~4096 expansions) and open-set exhaustion → `PathResult.Failed`; a blocked goal cell is resolved to the nearest walkable cell (ring search ≤ 8 cells out) so clicking "on the wall" still stops the agent next to the wall.
11. **Registration order:** both pathfinding systems register after `PhysicsSystem`, before `ScriptComponentSystem`. Scripts run last, so a script's `RequestPath` in frame N is enacted frame N+1 ("next frame" contract).
12. **Frame update policy, not FixedUpdate** — kinematic transform movement must run per-frame; physics steering happens per physics step inside the physics-mode system.

---

## Architecture

```
Engine/Gameplay/Pathfinding/
├── NavigationGrid.cs        ← walkability snapshot + world<->cell conversion (the tilemap seam)
├── AStarPathfinder.cs       ← pure A* (map-agnostic, fully unit-testable)
└── PathResult.cs            ← status enum + waypoint list

Engine/ECS/Components/
└── PathfinderComponent.cs   ← request + agent settings + state (inspector attributes)

Engine/ECS/Systems/
├── PathfindingSystemBase.cs ← shared path-BUILDING logic (abstract movement step)
├── KinematicPathfindingSystem.cs  ← writes TransformComponent directly
└── PhysicsPathfindingSystem.cs    ← steers Aether body velocity; physics owns position
```

## `PathfinderComponent` shape

```csharp
public class PathfinderComponent : GameComponent
{
    // --- Request (script-written, system-consumed) ---
    public Vector2 TargetPosition { get; private set; }
    public void RequestPath(Vector2 worldTarget);   // bumps an internal request id
    public void ClearTarget();                       // → Idle

    // --- Agent settings (inspector-editable, live-readable every frame) ---
    [Min(0)] [Step(1)] public float MoveSpeed = 100f;    // px/sec
    public PathMovementMode MovementMode = PathMovementMode.Auto;
    public bool AllowDiagonals = true;
    [Min(0)] public float StoppingDistance = 4f;         // px, final waypoint snap
    public bool PathSmoothing = true;                    // LOS string-pulling
    public bool AllowAgentOverlap = true;

    // --- State (system-owned; scripts read-only) ---
    public PathState State { get; }        // Idle | Pending | Following | Completed | Failed
    public IReadOnlyList<Vector2> CurrentPath { get; }   // world-space waypoints
    public event Action<PathResult> PathCompleted;        // scripts subscribe
}
```

The API contract, per the original motivating example: a user script handles a click, decides by state, and calls `pathfinder.RequestPath(target)`; the system notices the pending request on the next frame, builds the path from tilemap walkability, and moves the entity.

## `AStarPathfinder` core (map-agnostic forever)

- Static/pure: `(NavigationGrid, Point start, Point goal, AStarOptions) → PathResult`. No ECS, no scene.
- Binary min-heap open set; flat `int[] cameFrom` + `float[] gCost` indexed by `y * width + x`; no per-node allocations.
- Manhattan heuristic (4-neighbor), octile (8-neighbor). Costs: orthogonal 1.0, diagonal √2.
- Corner-cutting prevention per decision 7.
- Node budget → `Failed` (decision 10).
- Optional Bresenham LOS smoothing pass merging visible/collinear waypoints (~40 lines; makes movement look dramatically less robotic; flag-gated).

## `NavigationGrid` (the only tilemap-coupled layer)

- Snapshot `bool[,] _blocked` the same dimensions as the map grid; built from walkability decision 6.
- **Cached with a `Map.Version` int** (new, small change to the tilemap — bumped on grid writes/resize/data rebuild); the system rebuilds only when the version changes. Never per-query O(w·h) scans, never stale grids.
- `WorldToCell(Vector2)` = `(int)Math.Floor(world / tileSize)`; `CellToWorld(Point)` = cell * tileSize + tileSize/2 (cell center). Matches the render system's projection; designed as the swappable seam for isometric/dual-grid projections post-refactor.
- Unresolved `TileDatabase` → walkable, no throw (anchors above).

## Systems

- `PathfindingSystemBase`: per-frame flow — (1) grid upkeep (`ActiveMap`, version check); (2) for each entity with a pending request: validate/clamp target, resolve blocked goal (ring search), run A*, store waypoints, `State = Following` or `Failed` + event; (3) abstract movement step.
- `KinematicPathfindingSystem`: matches `Query.Has<PathfinderComponent>().And<TransformComponent>().Not<PhysicsBodyComponent>()` (or explicit `Kinematic` mode); advances along waypoints at `MoveSpeed * deltaTime`, writing `TransformComponent.WorldPosition`; final waypoint within `StoppingDistance` → `Completed` + event.
- `PhysicsPathfindingSystem`: matches `Query.Has<PathfinderComponent>().And<TransformComponent>().And<PhysicsBodyComponent>()` (or explicit `PhysicsBody` mode); converts the current waypoint direction × `MoveSpeed / PixelsPerMeter` into the body's linear velocity each step; arrival = velocity damping within `StoppingDistance`. Physics resolves collisions; the pathfinder only steers.
- Both: `UsedInEditor = false`; retargeting mid-path re-paths from the entity's *current* cell (no teleport reset).
- Registered in `SystemsManager` ctor per decision 11.

## Implementation phases

1. **Phase 1 — Pure core:** `NavigationGrid`, `AStarPathfinder`, `PathResult` + unit tests (no ECS). Independent of everything else; can start immediately once the refactor lands.
2. **Phase 2 — Component + systems:** `PathfinderComponent`, `PathfindingSystemBase`, both systems, `Map.Version` counter, registration in `SystemsManager`.
3. **Phase 3 — Integration:** end-to-end tests, YAML round-trip test for the component, example script wiring (click → `RequestPath`).
4. **Phase 4 — Polish/optional:** LOS smoothing flag default-on validation, overlap-toggle behavior tests, editor debug draw of `CurrentPath`, physics-mode acceleration/arrival feel.

## Verification

- Unit tests (`Engine.Tests`, xUnit, patterns from `PhysicsSyncTests.cs` / `FixtureMapTests.cs`): A* correctness (straight line, around-obstacle, unreachable → `Failed`, corner-cut rejection, budget timeout); `NavigationGrid` walkability incl. empty/unresolved-data cells; world↔cell round-trip; blocked-goal nearest-walkable.
- Integration: kinematic end-to-end (request → stepped `GameScene.Update` → transform reaches target; mid-path retarget), physics-mode (body velocity steered, transform synced by `PhysicsSystem`), overlap-flag behavior.
- Component YAML round-trip (`MapRoundTripTests.cs` pattern).
- Build affected `.csproj` individually; never the full `.sln` on this machine.
- Docs on landing: one item in `docs/15-beta-todo.md`, status line in `docs/00-status-and-scope.md`, a section in `docs/02-ecs.md`.
