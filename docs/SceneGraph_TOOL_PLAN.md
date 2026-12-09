# Scene Graph Tool Plan

Plan for a node-based scene editor: a graph canvas that is a **live projection of the `.scene` file** — every GameObject, Component, System, and Manager in the active scene becomes a node carrying its inspector fields, with GameObject→component membership edges and wireable GameEvent edges. Status: **in implementation (2026-12-08)** — Phases 1–4 landed (read-only projection, field editing, mutations, GameEvent wiring), tracked as `SG1` in `docs/15-beta-todo.md`; Phase 5 (sidecar layout, group boxes) and Phase 6 (verification) remain.

This is the tool the tree-based hierarchy tools (Unity/Godot/Unreal) don't have. Prior art and how it differs:

- **CryEngine Flow Graph** — closest historical match: nodes were placed scene entities wired event-to-event. Deprecated rather than evolved, and the graph was a *copy* of entity data.
- **Dreams (Media Molecule)** — logic gadgets attached to objects, wired object-to-object.
- **TouchDesigner / Houdini / Notch** — the scene *is* a node network, but nodes are procedural operators, not serialized entities; no data-binding problem.
- **Unity/Godot/Unreal graphs** (Blueprints, Shader Graph, VisualScript) — logic or dataflow, never scene structure.

The differentiator here: the graph **is** the scene. Same serialized data, no parallel model to drift.

## Design summary (decisions locked)

| Aspect | Decision |
|---|---|
| Architecture | Standalone React tool reusing `GraphEditorTool.jsx` canvas primitives (pan/zoom, ports, edges); new `SceneGraphToolService` in `Editor.Backend` |
| Data model | **Live projection** of the `.scene` file — no serialized graph asset, no `.nodetype.yaml` descriptors, no `INodeEvaluator` |
| Writes | All edits route through the **existing scene commands** (`entity.*`, `component.*`, `property.set`, `lifecycle.*`) — inspector/hierarchy update live, undo/redo works, DTO boundary rules hold |
| Scene switcher | Top toolbar mirrors the hierarchy tool's scene switcher (`scene.list` / `scene.activate`); canvas auto-populates from the active scene |
| Node types | GameObject, Component, System, Manager — generated per scene from serialized data |
| Node disclosure | Three modes: **collapsed** (name + type icons) / **summary** (key fields) / **expanded** (full inspector fields). Default collapsed, click to expand — full-fields-always does not scale |
| GameEvent edges | A pin per GameEvent property on a component node; drag to a target component node; method dropdown from the existing schema cascade. Edge payload is the flattened triple `{ TargetGameObjectId, TargetComponentTypeName, MethodName }`. **Deleting an edge clears the event** (matches inspector cascade-clear semantics) |
| Selection sync | **Bidirectional**: click node → `selection.set` (highlights hierarchy, later viewport); `SelectionChanged` event → pulse/scroll to node in canvas |
| Group boxes | Unity-style comment boxes: editable title, rendered behind nodes, pure canvas metadata — **not** scene data |
| Layout persistence | Sidecar file next to the scene (`.scenegraph`), keyed by entity GUID; stores node positions + disclosure modes + group boxes. Never inside the `.scene` file |
| Save | Reuses the existing `scene.save` path; the graph never serializes scene content itself |
| Play state | Read-only during play — match the inspector's play-mode policy |

## What is deliberately NOT reused

The B2 graph framework is built around a graph asset that is itself serialized data (`.graph` YAML, evaluated at runtime). The scene graph is the opposite — the canvas is a bound view:

- **Not reused:** `GraphSerializer` (`Engine\Serialization\GraphSerializer.cs`), `*.nodetype.yaml` descriptors (scene nodes are dynamic per scene, not static node types), `INodeEvaluator` / `NodeEvaluatorRegistry` / `GraphSystem` (`Engine\Runtime\NodeGraphEvaluation.cs:14`, `Engine\ECS\Systems\GraphSystem.cs:17`).
- **Reused:** the React canvas primitives from `GraphEditorTool.jsx` — view state + pan (`:179`, `:395-396`), wheel zoom (`:410-416`), port hit-testing (`:11`, `:91-96`) — the tool manifest pattern, and `PropertySchemaService` for field schemas/values and GameEvent target→component→method cascading (`Editor.Backend\Properties\PropertySchemaService.cs:32-199,328-468`).

## Existing surface (verified anchors)

| Need | Existing command / event | Anchor |
|---|---|---|
| Scene list + switcher | `scene.list`, `scene.activate` | `Editor.Backend\Scenes\SceneCommands.cs:29,56-77` |
| Save scene | `scene.save` | `Editor.Backend\Scenes\SceneCommands.cs:38-54` |
| Scene contents | hierarchy refresh DTO (`SceneEntityDto`: id, parentId, order, depth, name, isActive, componentTypeNames) | `Editor.Backend\Scenes\SceneHierarchyDtos.cs:3`, `Editor.Backend\Scenes\HierarchyCommands.cs:31` |
| Add/delete/rename GO | `entity.add`, `entity.delete`, `entity.rename`, `entity.reparent` | `Editor.Backend\Scenes\EntityCommands.cs:33-72` |
| Component types / add / remove | `component.types.list`, `component.add`, `component.remove` | `Editor.Backend\Scenes\ComponentCommands.cs:31,41,55` |
| Field read/write | `property.describe`, `property.get`, `property.set` | `Editor.Backend\Properties\PropertyCommands.cs:37,56,76` |
| Systems/Managers list + add/remove | `lifecycle.list`, `lifecycle.addManager`, `lifecycle.removeManager`, `lifecycle.addSystem`, `lifecycle.removeSystem` | `Editor.Backend\Scenes\LifecycleCommands.cs:33-82` (payload shape consumed at `ManagersSystemsTool.jsx:88-93`) |
| Selection | `selection.set` / `SelectionChanged` | `Editor.Backend\Scenes\HierarchyCommands.cs:40`, `Editor.Backend\Events\EditorEventTypes.cs:21` |
| Live refresh triggers | `ActiveSceneChanged`, `SceneHierarchyChanged` | `Editor.Backend\Events\EditorEventTypes.cs:5,18` |
| Frontend dispatch | `sendCommand` + event subscription | `Engine.Frontend\frontend\src\bridge.js:65`; echo-suppression pattern at `InspectorTool.jsx:8-13` |
| GameEvent runtime | `GameEvent` = TargetGameObject / TargetComponentTypeName / MethodName triple, cached-delegate invoke | `Engine\Runtime\GameEvent.cs:16-23,28-76`; serialized shape at `docs/03-projects-and-serialization.md:44` |

Scene commands declare `EditorEventTypes` emissions per command (e.g. `SceneCommands.cs:63-65`), so the graph tool subscribing to the same events refreshes automatically when edits come from the hierarchy or inspector.

## Phase 1 — Read-only projection

1. **`SceneGraphToolService`** (`Editor.Backend\Scenes\` or new `Editor.Backend\SceneGraph\`): builds node/edge DTOs from the active scene session.
   - One node per GameObject (from hierarchy DTO), one node per component (owner id + type name), one node per scene system/manager (from `lifecycle.list` payload).
   - Membership edges: GameObject → its components (the `componentTypeNames` on `SceneEntityDto` + component detail queries).
   - `scenegraph.list` / `scenegraph.get` commands registered on the `CommandCatalog`; **all read-only** (`MutatesScene: false`).
   - Reuses `PropertySchemaService.GetSchema` / `property.get` per node for field data — no new property pipeline.
2. **`SceneGraphTool.jsx`** — new component forked from `GraphEditorTool.jsx` canvas primitives:
   - Top toolbar scene switcher (`scene.list` / `scene.activate`), mirroring the hierarchy tool.
   - Auto-populate on open and on `ActiveSceneChanged`; re-render on `SceneHierarchyChanged` (echo-suppress own-source refreshes, pattern: `InspectorTool.jsx:8-13`).
   - Node disclosure modes: collapsed / summary / expanded. Default collapsed; expand loads fields lazily via `property.describe`/`property.get`.
   - System/Manager nodes show serialized public fields only.
   - Distinct edge styling: membership (solid gray) vs GameEvent (colored, directional, labeled with method name) — membership edges only in this phase.
3. **Bidirectional selection sync** — node click → `selection.set`; subscribe `SelectionChanged` → highlight + scroll-to-node.
4. Search / jump-to-node — filter box, zoom-to-result.

> **Phase 1 deviation (2026-12-08):** System/Manager nodes show the `lifecycle.list` detail line (update policy / assembly) instead of "serialized public fields only" — `PropertySchemaService.GetSchema` resolves `GameComponent`/`GameObject` types only and `property.get` requires an `entityId`, so lifecycle objects have no property path without building a new property pipeline (which the plan forbids). If serialized lifecycle fields are wanted, that pipeline is a Phase 2+ decision, not Phase 1 work.

> **Phase 3 deviation (2026-12-08):** The plan's "cascade-clears GameEvent pins" premise is false — verified: neither the backend (`Engine\ECS\GameObject.cs` `RemoveComponent`, `Editor.Backend\Scenes\EditorSceneSession.cs` `RemoveComponent`) nor the inspector's removal path clears GameEvent triples referencing the removed component. The graph therefore invents no extra clearing and matches real inspector semantics; dangling triples silently no-op at runtime (`Engine\Runtime\GameEvent.cs:52-56` target-lookup miss) but persist in the serialized scene. Recorded in `docs/10-known-issues.md`; fixing the leak engine-side is a separate decision, not graph-tool work. Also: re-hooking a component does not move it — `component.add` instantiates a fresh component, so values are replayed (or confirmed) by the tool; see the re-hook implementation for the chosen policy.

> **Phase 4 deviations (2026-12-08):** (1) "Orphan component nodes (unhooked)" is unimplementable as stated — a component node derived from the hierarchy is by construction hooked; `scenegraph.validate` instead flags live entities unreachable from the hierarchy DTO (their components get no nodes), which is the real authoring gap. (2) Method/target existence checks compare **Ordinal** against live components: the runtime (`GameEvent.Invoke`) binds case-sensitively, so case-drifted triples get their own warning rather than projecting as `ok`. (3) The event write path walks the inspector's 3-step cascade (`target||` → `target|comp|` → `target|comp|method`) — `TryConvertGameEvent` discards downstream halves on upstream change, so a single token can't set all three; edge delete sends one empty `property.set` (verified equivalent to the inspector's "None").

**Verification gate:** stress test at ~200 nodes (scripted scene) before proceeding. This decides whether canvas virtualization is real Phase-1 work or a later concern. The user's manual test read fine at ~25 collapsed nodes.

## Phase 2 — Field editing

1. Node field edits go through the existing `property.set` write path (`Editor.Backend\Properties\PropertyCommands.cs:76`) — no new write surface. Inspector/hierarchy update live because they already subscribe to the emitted events.
2. Self-source echo suppression so an in-flight `property.set` round-trip doesn't clobber the node's local edit state (pattern: `InspectorTool.jsx:309,744`).
3. GameEvent **values** display read-only at this stage (method triple shown as text on the pin); wiring comes in Phase 4.
4. Play state: disable field editing while playing (match inspector behavior — confirm current policy during implementation).

## Phase 3 — Mutations

1. **Right-click canvas** → add GameObject (`entity.add`), add Component (type list from `component.types.list` — same dropdown as the inspector's add-component), add System / add Manager (lists from `lifecycle.availableSystems` / `availableManagers`, mirroring the Systems & Managers tool).
2. **Hook/unhook membership** — dragging a component node onto a GameObject node (or connecting ports manually) issues `component.add`; disconnecting issues `component.remove`. Cascade-clears GameEvent pins that referenced the removed component (same semantics as inspector removal).
3. GameObject delete (`entity.delete`) removes the node plus its component nodes and any outgoing GameEvent edges, with a confirm when edges are lost.
4. Rename inline on the node header (`entity.rename`).
5. All mutations emit the standard events, so hierarchy/inspector stay in sync with no extra code.

## Phase 4 — GameEvent wiring

1. **Event pins**: each GameEvent property on a component node renders as an output pin (source = the GO+component owning the event); target component nodes expose input pins.
2. **Drag-to-wire**: dropping an edge onto a target component node opens the method dropdown — reuse the existing target→component→method cascade from `PropertySchemaService` (`Editor.Backend\Properties\PropertySchemaService.cs:328-468`) rather than duplicating the reflective scan.
3. **Edge payload** = the flattened triple (`TargetGameObjectId`, `TargetComponentTypeName`, `MethodName`), written via `property.set` on the event property. Deleting the edge clears the triple.
4. **Validation** (`scenegraph.validate`, thin wrapper mirroring `GraphToolService` validation patterns at `Editor.Backend\Graphs\GraphToolService.cs:19,229,289`):
   - Orphan component nodes (unhooked), dangling GameEvent methods (target component removed / method no longer exists), duplicate GameObject names.
   - Flag known GameEvent pitfalls from `docs/10-known-issues.md:18` (short-name vs full-name drift, zero-arg `void` only) directly on the pin/edge as warning badges.

## Phase 5 — Polish

1. **Sidecar layout persistence** — `.scenegraph` next to the scene file: node positions, disclosure modes, group boxes, keyed by entity GUID. Load on open; save with the tool's own save action (never into the `.scene` file). New nodes without saved positions auto-place near their parent/owner.
2. **Group/comment boxes** — Unity-style boxes rendered behind nodes: editable title (double-click), drag to move, nodes visually associated by overlap but **not** semantically grouped (pure metadata).
3. Minimap; sticky zoom levels; edge routing cleanup; undo toast feedback for destructive edge clears.

## Phase 6 — Verification

- Build affected projects individually (.NET 8, `-v q --nologo`).
- Command-surface tests: node edits produce identical serialized results to the equivalent hierarchy/inspector command (compare `.scene` YAML before/after both paths on a scratch copy).
- Round-trip: open scene → populate → mutate → `scene.save` → reload → graph repopulates identically; sidecar survives scene edits (GUID keying) and tolerates deleted entities (stale layout entries dropped silently).
- GameEvent wiring round-trip: wire event on canvas → verify serialized triple matches an inspector-authored one byte-for-byte; delete edge → triple cleared.
- Manual smoke test on a scratch copy of `D:\GameDevelopment\TestFolderEngine\TestProject\` (no changes to saved originals).
- `Engine.Tests` if any engine-side files are touched (target: none — this tool should stay entirely in `Editor.Backend` + frontend).

## Risks / notes

- **Scale**: 200-node scenes with expanded fields may need canvas virtualization — the Phase-1 stress test decides. Collapsed-by-default is the primary mitigation; full-fields-always was rejected for exactly this reason.
- **Echo loops**: the graph, hierarchy, and inspector all subscribe to the same events; every tool suppresses self-echo (existing pattern at `InspectorTool.jsx:8-13`, `TimelineEditorTool.jsx:9`). The graph tool must do the same for `scenegraph.*` sources or it will fight the other two.
- **Layout sidecar drift**: node positions keyed by GUID go stale when scenes are copy-pasted or entities are re-created; stale entries are dropped on load, never written back to the scene.
- **Group boxes are visual only** — deliberately not persisted into the scene and not a semantic grouping; if a "folders" feature is wanted later it belongs in the hierarchy, not here.
- **WinForms**: untouched — the React/Photino surface is the current path per `docs/07-editor-internals.md` and `docs/08-react-editor-boundary.md`.
- **Queue**: when implementation starts, add the item to `docs/15-beta-todo.md` (the only active queue) with a pointer to this plan.
- Naming used here: `SceneGraphToolService`, `scenegraph.*` commands, `SceneGraphTool.jsx`, `.scenegraph` sidecar — rename freely before implementation starts.
