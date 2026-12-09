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
- `permissions`: `scene:read`, `scene:write`, `selection:write`, `property:read`, `tools:manage`

## Commands used

- `scenegraph.list`
- `scenegraph.get`
- `scene.list`
- `scene.activate`
- `selection.set`
- `property.describe`
- `property.get`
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
