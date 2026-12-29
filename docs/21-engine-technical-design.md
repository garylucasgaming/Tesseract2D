# 21 — Engine Technical Design

**Status:** `Presentation Draft` — a narrative, presentation-oriented overview of Tesseract2D's technical design, intended for a technical audience (peers, reviewers, interviewers). It synthesizes [00-status-and-scope.md](00-status-and-scope.md) through [10-known-issues.md](10-known-issues.md); for the canonical, per-subsystem status tables and reality anchors, always defer to [00-status-and-scope.md](00-status-and-scope.md).

> **Framing note:** This engine is deliberately unfinished and unashamed of it. Alpha v1 was realized on 2026-12-04 and is not released. Everything in this document describes what is *actually built and working today* unless explicitly flagged as partial, stubbed, or aspirational — and the final section lays that all out honestly, because the interesting engineering tradeoffs in a project like this live in what you chose *not* to build yet.

---

## 1. Why build an engine at all?

Tesseract2D is a custom 2D game engine built on **MonoGame 3.8.x**, with **Aether Physics2D 2.2.0** for physics, a Unity-flavoured ECS, YAML-based serialization, and a data/database system inspired by Unity's ScriptableObjects. It targets `.NET 8` (`Engine.Core`) and is pinned to `.NET 8.0.428` by `global.json` for reproducible CI builds.

The honest answer to "why" is a set of design goals that commercial engines make hard or impossible:

1. **A framework-agnostic core.** `Engine.Core` (`Engine/`) is a standalone 2D engine library that knows nothing about any editor. It is consumed by interchangeable front ends and platform hosts. This is not an aspiration — it is enforced by a test.
2. **An editor as a *client*, not a parasite.** The long-term architecture is a real API boundary between the engine and its editor: the editor talks to the engine through commands, events, and DTOs, never through shared mutable state.
3. **Unity ergonomics without Unity.** `GameObject` = entity, components with `OnEnabled()`/`OnDisabled()`, scripts with `Start()`/`Update()`, scenes, prefabs, "managers," and ScriptableObject-like data assets. The vocabulary is deliberately familiar so that anyone who has shipped a Unity game can read this codebase.
4. **Serialization you can read.** Every scene, tilemap, prefab, spritesheet, and database on disk is human-readable YAML (plus one JSON project manifest), versioned on a per-format axis.
5. **Scope discipline.** 2D only. DesktopGL only for Alpha. No 3D, no Lua/Vulkan (networking landed 2026-12 — see [00-status-and-scope.md](00-status-and-scope.md)); the `Engine.Gameplay` placeholder is empty and the abandoned `GISM` markup experiment is untouched. Constraints like these are what allow a solo-scale codebase to feel coherent.

What exists today: the core ECS with queries and system scheduling, Aether physics integration with typed collision callbacks, an A* pathfinding layer over the tilemap, full project/scene/prefab/database serialization, an additive multi-scene runtime, a shared `GameHost` frame loop, and a complete Photino/React editor (the sole editor since the WinForms editor was removed 2026-12-11) with a live native viewport and roughly two dozen built-in tools.

---

## 2. The layer architecture

The repository is organized as a strict dependency picture, and the dependency arrows only point one way:

```text
                    ┌────────────────────────────┐
                    │   Engine.Frontend          │  Photino/React UI + native
                    │   (net8.0-windows)         │  DesktopGL viewport window
                    └──────────┬─────────────────┘
                               │ references ONLY
                               ▼
                    ┌────────────────────────────┐
                    │   Editor.Backend           │  headless editor services:
                    │   (net8.0)                 │  command dispatcher, DTOs,
                    └──────────┬─────────────────┘  compilers, tool registry
                               │ references
                ┌──────────────┴──────────────┐
                ▼                             ▼
   ┌─────────────────────┐        ┌─────────────────────┐
   │   Engine.Core       │        │   Engine.Content    │
   │   (net8.0 library)  │        │   (.xnb builder exe)│
   │   MonoGame DesktopGL│◄───────┤                     │
   │   + Aether Physics  │  refs  │                     │
   └─────────────────────┘        └─────────────────────┘
            ▲
            │ consumed by
   ┌────────┴──────────────────────────────────────────┐
   │  Engine.Desktop.Host (reusable DesktopGL shell)   │
   │  Engine.Desktop (sample wrapper) · platform stubs │
   └───────────────────────────────────────────────────┘
```

The load-bearing rule of the entire repository: **`Engine.Core` must never depend on an editor.** This is checked by `Engine.Tests/ArchitectureTests.cs`, which asserts two things — that the engine assembly declares no `EditorContextManager` type, and that it references no `Editor*` assembly. The original WinForms editor violated this with a static bridge; when that editor was deleted in December 2026, the bridge went with it, and per-session state now flows through injected objects (`IEngineContext`, `SessionGlobals`) instead. The static `.Current` shims that remain are compatibility surfaces only — new code is expected to inject.

A second, subtler rule keeps the *editor UI* decoupled too: `Engine.Frontend` (the Photino/React shell) references `Editor.Backend` and **nothing else** — no `Engine.Core`, no `Engine.Content`. The React code cannot accidentally reach into engine internals; if a view needs data, the backend must be extended to expose it as a DTO.

What each layer owns:

| Layer | Owns | Deliberately does not own |
|---|---|---|
| `Engine.Core` | Simulation, ECS, rendering primitives, physics, serialization, databases, injectable context/session, the `GameHost` loop | React UI, project browsing, script compilation, file dialogs |
| `Editor.Backend` | Project/scene/hierarchy/inspector DTOs, script build + hot reload, content build trigger, gizmo input, play/stop | Serialization formats, component behavior, physics — it delegates the frame loop to `GameHost` |
| `Engine.Frontend` | React panels, tool manifests, message transport, viewport window plumbing | All `Engine.Core` objects — `Editor.Backend` owns those exclusively |
| Platform hosts | MonoGame `Game` lifecycle, graphics device, renderer/input adapters | Scene graph, editor tooling |
| `Engine.Content` | Transforming source assets into `.xnb`/copied output | Game logic |

Two framework stacks coexist, cleanly separated: everything maintained runs **MonoGame 3.8.x**; `Engine.Web` and `Engine.Multiplatform` are isolated **KNI/nkast 4.2.9001** experiments that do not reference `Engine.Core` at all. There is no FNA in this repository.

---

## 3. The ECS: ownership, lifecycle, and scheduling

This is the heart of the engine and the deepest part of the design.

### 3.1 Ownership model

Every scene is a `GameScene` that owns its entire world — entities, systems, managers, physics, databases, maps, and root `GameObject`s. Every `GameObject` carries a back-reference to its owning scene (`ContextScene`), which is how components resolve scene services without global lookups.

A separate `GameSpace` object exists as a host-owned "space" wrapper: `GameHost` owns a single instance and mirrors the primary active scene into it at activation time (with an `internal set` — user code is not allowed to assign it). The name distinction matters and recurs throughout the codebase: `GameScene` is the actual runtime scene; `GameSpace` is the host's handle on the primary one.

### 3.2 Construction, finalization, and destruction

`GameScene`'s constructor creates its managers and guarantees at least one 25×19 map — there is no such thing as a map-less scene in this engine, which keeps tilemap code paths total. After construction (or after deserialization), `InitializeManagers()` runs an idempotent pass that ends in `FinalizeInitialization()`, which re-binds every manager's `ContextScene` back-reference and rebuilds `SystemsManager`'s warm caches. The scene loader calls this before returning a loaded scene, so a scene is always coherent by the time caller code sees it.

Destruction is a recursive, Unity-style teardown with real hardening: an `_isDestroyed` re-entrancy guard protects against double-destroy and re-entrant `OnDestroy` callbacks; `OnDestroy` fires on each component *while hierarchy links are still valid*; children are then destroyed recursively over a snapshot of the child list (safe against mutation during callbacks); and each node deregisters from the `EntityManager`, which evicts it from system warm caches.

Registration is equally deliberate: `EntityManager.AddEntity` auto-adds a `TransformComponent` if one is missing, registers components into exact-type buckets for fast queries, and fires the creation event that `SystemsManager` uses to maintain its caches.

### 3.3 Two lifecycles, on purpose

The engine has two component lifecycle families, and they are intentionally distinct:

- **`GameComponent`** — the general component base. `isEnabled` is `false` by default on the class but both `AddComponent` paths auto-enable on registration. Toggling `isEnabled` fires `OnEnabled()` / `OnDisabled()`.
- **`ScriptComponent`** — the gameplay-script base, driven by the built-in `ScriptComponentSystem`. It declares `Start()`, `Update()`, `OnEnable()`, `OnDisable()` (note: no "d"). Toggling the *GameObject's* `isActive` fires script enable/disable and resets `hasStarted` so `Start()` re-runs cleanly on re-activation.

The docs carry a standing rule — **do not merge these lifecycles** — because the split is load-bearing: components answer "is this piece of the object turned on?", scripts answer "is this gameplay behaviour running this frame?". It is the same distinction Unity makes between component enabled-state and behaviour objects, preserved deliberately.

`TransformComponent` cannot be removed (`RemoveComponent` throws), `GameComponent.Parent` is getter-only with `GameObject.SetParent` as the single mutation entry point, and hierarchy mutations automatically register unregistered children in the owning scene. Invariants like these mean the ECS cannot be corrupted through its public API — a property worth more than flexibility in a project edited by a live tool.

### 3.4 Queries and the warm-cache trick

The query API is fluent and polymorphic where it counts:

```csharp
var q = Query.Has<TransformComponent>()
          .And<SpriteComponent>()
          .Not<UIElementComponent>();
```

`Has<T>` matches polymorphically (assignability check), while the underlying storage and `GameObject.HasComponent<T>` are exact-type. Query evaluation is planned: the A17 query planner resolves `Has<T>` and "And of Has" shapes directly from the `EntityManager`'s exact-type component buckets — O(1)-ish set intersection instead of a scene scan — and falls back to linear scanning only for `Or` / `Not` clauses. That's a conscious cap: the shapes that dominate real 2D gameplay queries are indexed; the exotic ones still work, just slower.

On top of queries sits the scheduling core. `SystemsManager` keeps a **per-system warm cache** — a `HashSet<GameObject>` of entities that match that system's required-components query and are active. The cache is reconciled on every entity lifecycle event, and *reactive* systems (`EntityUpdate` policy) fire only on non-match → match transitions. So a query that would be expensive to re-run every frame is instead maintained incrementally, and each system's per-frame work touches only entities it can actually process.

### 3.5 System scheduling

`GameSystem` defaults to `IsEnabled = true`, `UsedInEditor = false`, and `UpdatePolicy = FrameUpdate`. Five update policies exist, each with a different driver:

| Policy | Driver |
|---|---|
| `FrameUpdate` | Variable per-frame delta (default) |
| `TickUpdate` | Fixed host tick (1/60 s in the editor) |
| `FixedUpdate` | Custom-interval accumulator, capped at 8 sub-ticks per frame while preserving the sub-interval remainder — classic "spiral of death" protection |
| `EntityUpdate` | Reactive: runs on a warm-cache match transition |
| `Manual` | Only via explicit `TriggerManualSystem<T>()` |

The `UsedInEditor` flag is the editor-integration story in miniature: systems marked `UsedInEditor = true` (transform propagation, sprite rendering, UI) keep running while the editor is in edit mode so the viewport renders a live scene; everything gameplay-only (physics, scripts, audio, animation, pathfinding) stops, and some of those systems additionally gate on `PlayState` explicitly.

Roughly twenty built-in systems are constructed and registered by the `SystemsManager` constructor in a fixed order — transform → input actions → audio → camera → animation → sprite rendering → physics → pathfinding (kinematic, then physics-steered) → scripts → UI render/layout/input, plus later additions (player/character controllers, animation tree, tilemap colliders, timeline, graph, lighting). There is no priority field; *order is registration order*, and duplicate concrete types are rejected. Fixed ordering is a tradeoff — simpler than a priority queue, and the built-in order is chosen so data flows correctly (e.g., animation pushes its frame onto `SpriteComponent` before the sprite renderer draws it).

---

## 4. Physics

Physics is Aether Physics2D 2.2.0 wrapped in a `PhysicsManager` per scene, with `PhysicsSystem` (fixed-tick, play-mode-only) as its driver:

- **Scale discipline:** the Aether `World` lives in `PhysicsManager.PhysicsSpace` with a fixed **64 pixels-per-meter** conversion. Bodies are created at `WorldPosition / PPM`; everything engine-facing stays in pixels.
- **Authority handoff per step:** before `Step`, any transform changed since last tick is pushed *into* the body (with small position/rotation epsilons so editor nudges don't fight the solver); after `Step`, dynamic/kinematic bodies write their pose *back* to the engine's `TransformComponent`. The engine transform and the physics body take turns being authoritative, which is what makes editor dragging and physics simulation coexist without jitter.
- **Late spawns and multi-colliders work:** an entity added mid-simulation gets its body and colliders initialized correctly, including multiple colliders per body.
- **Two collision callback surfaces:** the legacy `Action<GameObject>` delegates (owner-as-sender), and newer typed `Action<CollisionContact>` overloads that expose the other collider, body, and contact points. Caveat stated honestly: tilemap contacts carry no fixture `Tag`, so `otherCollider` is `null` on them — the typed surface is Partial for tilemaps.
- **Offset applied at shape construction:** all three collider types (box, circle, polygon) bake `Offset / PPM` into the shape geometry, so an offset never drifts relative to the body at runtime.

---

## 5. Pathfinding

Landed in December 2026 as a three-layer design that keeps the interesting algorithm pure and the engine coupling narrow:

1. **`AStarPathfinder`** (pure, map-agnostic): binary min-heap, flat cost arrays, Manhattan/octile heuristics, corner-cut prevention, a 4096-node budget (fails rather than freezing), and flag-gated Bresenham line-of-sight path smoothing. A ring-search `FindNearestWalkableCell` rescues blocked goals/starts.
2. **`NavigationGrid`** (the only tilemap-coupled layer): a `bool[,]` walkability snapshot built from the map's solid-cell data, with cell math delegated so isometric and dual-grid layouts come along for free (dual-grid forces square projection because its display lattice is offset from its logical cells).
3. **`PathfinderComponent` + two systems:** a request API on the component (`RequestPath` bumps an id, `ClearTarget` cancels), live-readable agent settings (`MoveSpeed`, `MovementMode` Auto/Kinematic/PhysicsBody, smoothing, agent overlap), and two drivers — `KinematicPathfindingSystem` writes the transform directly, while `PhysicsPathfindingSystem` steers an Aether body's velocity so physics owns position.

Both systems register between `PhysicsSystem` and `ScriptComponentSystem`, giving a clean contract: *request a path in frame N, move along it in frame N+1*. Grid snapshots rebuild only when `Map.Version` bumps, so tile painting invalidates caches precisely.

Deliberately out of scope in v1: multi-map/z-level pathfinding, real avoidance (reservations, steering), and editor debug-draw of paths. The seams for all three exist, but they aren't built — a good example of the project's "make it work, document the seam, defer" cadence.

---

## 6. Projects, serialization, and the reference problem

### 6.1 On-disk layout

`CreateNewProject` generates a canonical project tree, and `SolutionGenerator` writes a per-project solution with generated gameplay and desktop projects:

```text
<ProjectName>/
  Content/
    Assets/{Scripts,Textures,Fonts,Audio,Scenes,Prefabs,Databases,Spritesheets}/
    ProjectManifest.db          # JSON manifest (NOT SQLite)
    Bin/                        # built content output
  ProjectSettings/ProjectConfig.json
  Source/<ProjectName>.{Gameplay,Desktop}/
  Temp/
```

The manifest is a **version-1 JSON** document (`ProjectManifest.db`) holding engine/project metadata, the rendering target resolution (default 1280×720), registered scenes, startup scene, and the asset registry — with `ProjectLayout` validating that content/scene paths never escape the project root. Scenes, tilemaps, prefabs, spritesheets, and databases are all YAML. Recent-projects state lives in `%AppData%`. One quirk stated plainly: YAML *and* JSON coexist on purpose — the manifest is the one machine-managed JSON file; everything a human might want to read or hand-edit is YAML.

### 6.2 Versioning: three axes, not one

This is one of the subtlest design points. "Version" means three different things in this codebase, and they are deliberately not unified:

1. **`SerializationVersion.Current`** — the integer ceiling for YAML DTO file `Version` fields. Files above it throw; older ones load with a warning. This governs *file-format loadability only*.
2. **`ProjectManifest.EngineVersion`** — a free-form informational string recording which engine build a project was created with. Never validated; the backend actually prefers the assembly's informational version.
3. **`GameSpace.EngineVersion`** — a serialized string on the runtime game-space DTO. Nothing compares it to anything.

Every serializer DTO pins its own per-file `FormatVersion`, and a file missing `Version` deserializes as that format's *oldest* supported version — never as a future one. There is no migration hook yet; unsupported old formats fail loudly rather than half-upgrade.

### 6.3 The load pipeline

Scene load is a staged, multi-pass rebuild rather than one-shot hydration: instantiate entities and components → rebuild the `ParentId` hierarchy → add everything to the scene → resolve `$ref` cross-references → run `FinalizeInitialization()`. Two load modes exist: `strict: true` throws on malformed GUIDs, unknown types, or unresolved rows (used where corruption must fail loudly); the default mode warns and recovers.

Cross-object references are the hardest serialization problem in any ECS, and this engine solves it with four explicit `$ref` payload shapes (canonical full-type-name keys, legacy short names still accepted case-insensitively on load):

- **GameObject:** `{ $ref: <FullName>, Id: <guid> }`
- **GameComponent:** `{ $ref: <FullName>, GameObjectId: <guid>, ComponentType: <short name> }` — database rows have no owning GameObject, so `DataComponent` references add an `AssetId` key
- **GameEvent:** `{ $ref: ..., TargetGameObjectId, TargetComponentTypeName, MethodName }`
- **Database:** `{ $ref: ..., Id: <database guid> }`

Type resolution goes through a single cached `TypeResolver` that checks the **preferred gameplay assembly first** (so a hot-reloaded type shadows its stale twin), validates assembly identity, and rejects genuinely ambiguous short names. The cache is cleared whenever the gameplay assembly is reloaded — which matters because...

### 6.4 Hot-reloading gameplay code

User gameplay code never lives in the engine solution. Each project generates `Source/<Name>.Gameplay`, and the editor builds it with `dotnet build`, then loads the fresh DLL/PDB bytes into a **collectible `AssemblyLoadContext`** (`GameplayContext_<Guid>`). Build failures keep the previous assembly alive — you never lose your session to a compile error. On reload, the type resolver cache is invalidated and the editor exposes `scripts.reloadTypes`; the runtime's hot-reload policy is conservative by design: reload *requires* a scene reload (`scene.reload`), it does not attempt to rehydrate live instances. That honesty about what hot reload can safely do avoids the deepest class of hot-reload bugs entirely.

Component serialization surface: public instance fields and read/write properties only (skipping `gameObject`/`Parent` back-refs), with `[Ignore]` for YAML omission, `[Browsable(false)]` to hide members from editor property grids, and `[DatabaseIgnore]` for database grids. Unsupported member types are skipped with a per-member warning naming the component, member, and value type — silent data loss is not an option.

---

## 7. The data system: Databases and DataComponents

Databases are the engine's ScriptableObject analogue — data tables that serve both data-driven object templates and things like localization swapping, without a dedicated localization subsystem. A `Database` is a non-generic container keyed by `Guid` with named row lookup (`GetComponent(string)` matching `DisplayName` case-insensitively); rows are `DataComponent` subclasses authored in C#, edited through the editor's Database tool, persisted as `<Name>.database` YAML.

Design choices worth calling out in a presentation:

- **Deep clone via the serializer itself.** Both `Database.Clone()` and row-level `Clone()` are implemented as a round-trip through the serializer. One implementation of "deep copy" semantics, guaranteed to match what actually hits disk.
- **Two-pass reference wiring.** Rows import first, then a resolve pass re-wires `DatabaseReference`/`DataReference` fields once *every* row exists — the same staged pattern the scene loader uses.
- **Cross-database references re-wire at load.** A `DatabaseReference` pointing at a *different* `.database` file used to dangle; `DatabaseManager` now implements `IDatabaseRegistry` and runs a deferred rewire pass once all databases are loaded.
- **Placeholder databases, not dropped data.** If a database's row type can't be resolved (say, its gameplay assembly isn't loaded), the loader returns a placeholder that retains the raw rows and can be re-resolved later via `TryResolvePlaceholder`. Unloadable never means deleted.

---

## 8. Runtime: the frame loop

`GameHost` is the engine's shared frame loop — the single most important runtime object. Platform hosts own the MonoGame `Game` lifecycle and the graphics device; `GameHost` owns everything simulation-related:

```text
        ┌────────────────────────── one frame ──────────────────────────┐
        │                                                              │
  ┌─────┴─────┐   ┌──────────────┐   ┌───────────────┐   ┌──────────┐ │
  │   Input   │──▶│ Global (non- │──▶│ Per-scene     │──▶│  Host    │ │
  │ (poll or  │   │ scene)       │   │ managers      │   │ callback │ │
  │  captured)│   │ managers     │   │ (load order)  │   │ (before  │ │
  └───────────┘   └──────────────┘   └───────────────┘   │  scene   │ │
                                                        │  update) │ │
                                                        └────┬─────┘ │
                                                             ▼       │
                                            ┌──────────────────────┐ │
                                            │ Active scenes update │ │
                                            │ (load-order sequence)│ │
                                            └──────────┬───────────┘ │
                                                       ▼             │
                                        Fixed tick (1/60): physics   │
                                                       ▼             │
                                 Render: tilemaps → sprites/UI →      │
                                 host overlays/gizmos                 │
                                                      └───────────────┘
```

Several properties of this loop are worth presenting explicitly:

- **Additive multi-scene with total ordering.** `GameHost` loads every manifest scene, validates all paths, registers them in manifest order, and activates the startup scene. Each frame iterates active scenes in load-order-then-name order. `SceneManager` is purely an in-memory registry — it never touches disk; **all** disk loading and scene activation belongs to `GameHost`. The separation is absolute and documented as an invariant.
- **Game-wide managers tick before scenes and keep ticking across scene transitions** (they aren't scene-bound), which is how you build things like a persistent audio coordinator or cross-scene controller.
- **The `beforeSceneUpdate` hook** is the host's slot in the frame: the editor uses it for gizmo work and fixed-tick scheduling; the DesktopGL host uses it for physics tick accumulation. One well-defined injection point instead of many.
- **Zero active scenes is a safe no-op** — the loop is total over its input domain.
- **Letterboxed output:** `ViewportLayout.Fit` centers the manifest's target resolution (default 1280×720) inside the host rectangle with dark bars, so a project authored at a fixed resolution behaves identically in every host.

Context and session state are injected, not global: `IEngineContext` carries per-host project context (manifest, path helpers), and `SessionGlobals` carries per-session input manager, editor camera, viewport, and the action map (loaded from a YAML `GameplayInput.inputactions` at the project root). While playing, the `CameraSystem` writes the gameplay camera into the active scene; when stopped, renderers fall back to the editor camera — the same "who is authoritative now" pattern the physics loop uses.

The DesktopGL host boot sequence is a useful tour of the whole stack: resolve the project root (`--project`, env var, or walk-up search for `Content/ProjectManifest.db`) → load manifest → mount built content → force-load the gameplay assembly → run one priming render to wire the `ContentManager` → enable play state → mirror logs to `Temp/desktop.log`.

---

## 9. The editor boundary

The editor is a three-process-shape system that behaves like three clean layers:

```text
┌─────────────────────────┐  typed JSON commands/events  ┌─────────────────────────┐
│  Engine.Frontend        │─────────────────────────────▶│  Editor.Backend         │
│  Photino webview        │      (message bridge)        │  headless .NET host     │
│  React UI panels        │                              │  command catalog, DTOs, │
│  + native viewport win  │◀─────────────────────────────│  compilers, tool reg.   │
└─────────────────────────┘        events                └───────────┬─────────────┘
                                                                     │ owns
                                                              ┌──────▼──────┐
                                                              │ Engine.Core │
                                                              │ live scene  │
                                                              └─────────────┘
```

Key design decisions:

- **DTOs everywhere; engine objects never cross.** The backend flattens everything: `GameObject` → `Guid`, component → owner id + type name, database row → `AssetID`, `GameEvent` → entity id + component type + method name. The hierarchy DTO is a flat ordered list (`id, parentId, order, depth, name, isActive, componentTypeNames`) — deliberately not a tree, so the frontend can't get UI state and engine state tangled.
- **Threading is explicit, not locked.** The native viewport runs on a background thread calling `GameHost.Update`/`TickUpdate`/`Render`; commands dispatch synchronously on the UI thread; no locks are added (the concurrency envelope is a known, tracked limitation rather than an invisible one). Building concurrency guarantees into a single-user tool was judged premature; *naming* the threading model was not.
- **Play/stop is snapshot-based.** `Play()` saves the canonical scene to an in-memory snapshot; `Stop()` reloads it. No temp file, no partial rollback — and while playing, all mutating commands are rejected by the dispatcher. The editor physically cannot corrupt a scene through the play loop.
- **A command catalog of ~100 typed commands** (scene/hierarchy/entity, components/properties, databases, tile painting, project/files/assets, simulation/viewport/transforms, scripts/build, audio/spritesheets/input, tools/logs) paired with a typed event set (`SelectionChanged`, `SceneHierarchyChanged`, `SimulationStateChanged`, ...). The frontend is a pure function of these messages.
- **Property metadata as a service.** `PropertySchemaService` reflects component types into property-schema DTOs — respecting `[Browsable(false)]`/`[Ignore]`/`[DatabaseIgnore]` — so the Inspector renders from *engine-owned metadata* rather than duplicating reflection logic in React.
- **Extensible tools.** Built-in tools are `tool.json` manifests + React bodies; a `tools.create` wizard scaffolds new ones into the project. Tools are data, not code forks of the shell.
- **A live native viewport.** A real DesktopGL window renders the actual scene (tilemaps, sprites, UI, selection gizmos, tile painting) via `GameHost`, with a viewport-tools bar and mode gating (translate/scale/size/tile-paint). The React DOM cannot cover the native window — a genuine cross-technology limitation, documented rather than hidden.

The honest edge list: no viewport zoom, the local AI bridge pipe is unauthenticated (opt-out flag exists), and two GUI regressions are open. Landed 2026-12-13: public async build jobs (`build.jobs.start/status/cancel`) and an EyeDropper native GDI snapshot fallback (WebView path still preferred when available). The pattern across all of them: they're written down in `docs/10-known-issues.md` with anchors, not folklore.

---

## 10. Content pipeline and build

- **`Engine.Content`** is a headless builder that auto-generates MonoGame `.mgcb` rules from the project's assets: textures/fonts/audio compile to `.xnb`; `*.yml`, `*.cs`, `*.scene`, `*.prefab`, `*.data`, `*.database` are copied as raw assets (a single central extension list governs what's raw).
- **The build is invisible in the editor:** content builds trigger automatically on project open (coalesced per root, failure-isolated) — no "build content" button is needed for iteration.
- **Packaging:** `build.run { target: "desktopgl" }` builds content, recreates `<project>/Build/desktopgl`, and `dotnet publish`s the generated desktop project into it. One command from "open in editor" to a shipped folder.
- **CI:** `./scripts/build.ps1` builds the 9 maintained projects (3 of them xUnit suites) with TRX output; the full solution build is deliberately avoided on Windows because mobile workloads aren't part of the maintained surface.
- A `MockGame` sentinel exists solely to satisfy an external dev-branch hot-content loader. It is documented as do-not-delete/do-not-wire — a reminder that even a 20-line placeholder can be load-bearing, and the docs say so explicitly.

---

## 11. State of the world: what's real today

A presentation about a homemade engine earns credibility by being blunt. Current reality, condensed from the canonical status doc:

**Working today (functional in the active path):**
- ECS object model: hierarchy, lifecycle invariants, recursive destroy, warm caches
- The fluent query API with the A17 bucket-based planner
- The `GameHost` frame loop, additive scenes, manifest-driven configuration
- YAML scene/map/prefab/database serialization with `$ref` resolution and version gates
- Databases end-to-end: authoring, loading, reference round-trips, cross-database rewiring, placeholders
- A* pathfinding (pure algorithm + tilemap seam + both movement drivers)
- DesktopGL host boot from a project manifest, content build, script build/reload, Windows packaging via the editor's Build tool
- The Photino/React editor as the sole editor: command/event bridge, ~25 built-in tools, live viewport with gizmos and tile painting, property schema service

**Partial (works with caveats — each has named anchors in the status doc):**
- Lifecycle edge cases and the typed collision-callback surface (tilemap contacts lack fixture tags)
- YAML serializer edges (tile-data round-trip details, the hardcoded built-in-system skip list)
- Tilemaps & custom UI widgets
- React editor parity: scene/selection navigation polish, metadata-only file preview, native tool windows, two open GUI regressions
- Content pipeline (public async build-job commands `build.jobs.*` landed; sync `build.run` retained for the AI bridge)

**Stub / Experimental:**
- iOS/Android hosts and `Engine.Gameplay` are templates
- `Engine.Web` and `Engine.Multiplatform` are isolated KNI experiments with no `Engine.Core` reference
- The AI bridge and dev-branch hot-content pipeline are experimental conveniences

The framing to present with: this is a **complete vertical slice of a game engine** — a project goes from manifest → editable scene → compiled gameplay code → simulated physics → packaged DesktopGL build, entirely through the editor. What's missing is breadth (platforms, migration, edge hardening), not the spine.

---

## 12. Where it's going

Active work used to live in a single queue (`docs/archive/15-beta-todo.md`), which absorbed the refactor backlog as well; the Beta v1 queue closed 2026-12-13 with BF1–BF42 and the residue landed, and is archived. Remaining near-term themes visible in the current state: the `TrackedContentManager` key-normalizer (parked on MonoGame exposing its cache-key normalizer), the longer tail of platform targets, and any newly requested scope — all gated by the same 2D-only / DesktopGL-first scope discipline that got Alpha v1 realized on schedule.

The meta-point a technical audience should take away: every limitation in this document is written down somewhere in `docs/`, with source anchors, in a form that a future contributor (human or AI) can act on. For a solo-scale engine, the documentation *is* part of the architecture.

---

## Appendix A — Glossary of easy-to-confuse names

| Name | Actually is |
|---|---|
| `GameSpace` | Host-owned space wrapper; `GameHost` mirrors the primary active scene into its `ActiveScene` (`internal set`) |
| `GameScene` | The real runtime scene (entities, systems, managers, physics, maps, databases) |
| `SceneManager` | In-memory registry of named, load-ordered active scenes — **no disk I/O** |
| `GameHost` | Shared frame loop; **all** disk loading and scene activation lives here |
| `PhysicsSpace` | The Aether Physics2D `World` instance on `PhysicsManager` |
| `UISpace` | Enum (`Screen` vs `World`) for UI rendering space |
| `GameComponent` vs `ScriptComponent` | Two distinct lifecycles: `OnEnabled/OnDisabled` vs `OnEnable/OnDisable` + `Start/Update` — by design, do not merge |
| `ManagersManager` vs `SceneManager` vs `GameManager` | Per-scene manager registry vs. scene registry vs. an authorable per-scene service (`IsPersistent` currently inert) |

## Appendix B — Presentation notes (if you present this)

- The strongest through-line for a talk: **"decoupled by test, not by promise"** — `ArchitectureTests` enforcing the engine/editor boundary, `GameHost` owning all disk I/O, DTO-only editor transport, snapshot play/stop. Everything else is decoration on that spine.
- Good demo beats: paint tiles in the live viewport, hit Play, watch mutating commands get rejected, hit Stop and see the scene restored.
- The physics "authority handoff" (transform↔body per step) and the warm-cache query system are the two most presentable internal mechanisms — both are small, visual, and genuinely well-designed.
- When asked about scope cuts, the honest answers are the best ones: platforms are stubs by choice, migration hooks don't exist yet because formats are young, and the concurrency envelope is named rather than locked because the threading model is explicitly single-user.
