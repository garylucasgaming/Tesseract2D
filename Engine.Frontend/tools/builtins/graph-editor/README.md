# GraphEditor tool

Built-in tool window for authoring node graphs: it writes the engine-owned
`.graph` assets under the project's Graphs assets folder
(`Content/Assets/Graphs`), one graph per file. It is a normal tool bundle: copy
this folder with its `tool.json` into a project's `Tools/` directory, change
`id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `graph-editor`
- `apiVersion`: `1`
- `surface`: `react` (the pan/zoom node canvas needs custom interaction)
- `dock`: `center`
- `permissions`: `files:read`, `files:write`

## Commands used

- `graph.list`
- `graph.get`
- `graph.open`
- `graph.save`
- `graph.validate`
- `graph.nodeTypes`
- `command.describe`
- `tools.reload`

## Events consumed

- `ProjectFilesChanged`
- `CommandFailed`

All graph commands are public backend commands listed by `command.describe`;
this bundle needs no private path. Graphs are asset files only: nothing in the
tool applies to the live scene. Components bind a graph through a string
asset-key field (a `.graph` asset key without extension) and runtime systems
evaluate it with `Engine.Core.Runtime.GraphEvaluator`. The palette is served
by `graph.nodeTypes` from declarative `*.nodetype.yaml` descriptors; drag a
node type onto the canvas to create a node, drag between ports to connect
(incompatible port types are rejected client-side too), select a node or edge
and press Delete to remove it. `graph.save` emits `ProjectFilesChanged` so the
Assets browser refreshes.
