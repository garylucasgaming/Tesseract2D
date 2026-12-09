# Scene Graph tool

Built-in tool window showing the active scene as a node canvas: every
GameObject, Component, System, and Manager becomes a node, and GameObject →
component membership edges are drawn between them. The graph is a **live
read-only projection** of the `.scene` file — there is no graph asset behind it.
It is a normal tool bundle: copy this folder with its `tool.json` into a
project's `Tools/` directory, change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `scene-graph`
- `apiVersion`: `1`
- `surface`: `react` (the pan/zoom node canvas needs custom interaction)
- `dock`: `center`
- `permissions`: `scene:read`, `scene:write`, `selection:write`, `property:read`, `property:write`, `tools:manage`

## Commands used

- `scenegraph.list`
- `scenegraph.get`
- `scenegraph.validate`
- `scenegraph.layout.get`
- `scenegraph.layout.set`
- `scene.list`
- `scene.activate`
- `selection.set`
- `property.describe`
- `property.get`
- `property.set`
- `entity.add`
- `entity.delete`
- `entity.rename`
- `component.types.list`
- `component.add`
- `component.remove`
- `lifecycle.list`
- `lifecycle.addSystem`
- `lifecycle.removeSystem`
- `lifecycle.addManager`
- `lifecycle.removeManager`
- `command.describe`
- `tools.reload`

## Events consumed

- `ActiveSceneChanged`
- `SceneHierarchyChanged`
- `SceneLifecycleChanged`
- `SelectionChanged`
- `CommandFailed`

All `scenegraph.*` commands are read-only (`MutatesScene: false`) and emit no
events; refresh is driven by the standard scene events the tool subscribes to,
with echo suppression so its own activation/selection round-trips do not
re-trigger. Field data on expanded nodes is lazy-loaded through the existing
`property.describe` / `property.get` commands resolved by `scenegraph.get` —
no new property pipeline. Node clicks call `selection.set` (hierarchy/viewport
stay in sync); `SelectionChanged` scrolls the canvas to the selected node.
Phase 1 renders membership edges only; GameEvent wiring arrives later.

Phase 3 adds structure mutations through the existing scene commands only —
the graph itself stays a projection, `scenegraph.*` never writes. Right-click
menus add GameObjects (`entity.add`), components (`component.add`, type list
from `component.types.list`), and systems/managers (`lifecycle.addSystem` /
`lifecycle.addManager`, availability from `lifecycle.list`). Dragging a
component card onto another GameObject re-hooks membership (attach first, then
detach — `component.add` + `component.remove`); duplicate-typed components
(`#n>0` ids) are excluded because those commands address instances by type
name only. `entity.delete` confirms when component data is destroyed, and
GameObject headers rename inline (`entity.rename`, double-click or F2). Every
mutation emits the standard scene events, so hierarchy/inspector stay in sync,
and a rejected mutation (play mode) surfaces in the tool's inline error line.

Phase 4 adds GameEvent wiring. Every GameEvent property on a component node is
an output pin (`scenegraph.list` reads the schema through the shared
`property.describe` surface and the live value through `property.get`); every
component card exposes an input port. Dragging from a pin to a target
component card opens the method dropdown — the same list the inspector's
GameEvent row shows (`property.get` with the `gameEventComponentTypeName`
context; no duplicated reflective scan). Selecting a method walks the
inspector's cascade on the event property (`property.set` target → component →
method, mirroring `TryConvertGameEvent`'s "an upstream change discards the
downstream halves" rule). Right-clicking an edge (or clicking it and pressing
Delete) clears the triple with one empty `property.set` — the inspector's
target "None" semantics. `scenegraph.validate` re-runs with every graph
refresh and reports facts only (read-only): duplicate GameObject names, orphan
entities the hierarchy cannot reach, and per wired triple — missing target
GameObject/component, methods outside the declared zero-arg `void` list, and
full-name component keys (the known short-vs-full drift), plus partially
wired triples. Findings render as badges on the flagged pins and edges with
tooltips; triples pointing off-canvas render as dashed "dangling" edges
instead of being dropped.

Phase 5 adds layout persistence and canvas polish. A `.scenegraph` sidecar sits
next to the scene file and stores node positions, disclosure modes, and
comment boxes, keyed by node id (GameObject/component ids carry the entity
GUID; systems/managers key by FullName). It loads once per scene
(`scenegraph.layout.get`; stale entries for entities no longer in the scene are
dropped server-side and never written back) and is written ONLY by the
toolbar's **Save Layout** action (`scenegraph.layout.set`) — never during
drags, and never into the `.scene` file. Both commands stay
`MutatesScene: false`; the write declares `files:write` because it writes a
tool-metadata file next to the scene, not scene data. Double-clicking empty
canvas creates a Unity-style comment box (editable title, drag to move, resize
handle, Delete/right-click to remove) rendered behind all nodes — pure canvas
metadata, no semantic grouping. A corner minimap jump-navigates, wheel zoom
snaps to defined steps, near-coincident edges fan apart deterministically, and
clearing an event wire shows a toast whose Undo re-sets the previous triple
in-session.
