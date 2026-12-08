# NoiseEditor tool

Built-in tool window for authoring `.noise` sampler assets: it writes the
engine-owned `.noise` assets under the project's Noises assets folder
(`Content/Assets/Noises`), one noise graph per file. It is a normal tool
bundle: copy this folder with its `tool.json` into a project's `Tools/`
directory, change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `noise-editor`
- `apiVersion`: `1`
- `surface`: `react` (the pan/zoom node canvas and the preview panel need custom interaction)
- `dock`: `center`
- `permissions`: `files:read`, `files:write`

## Commands used

- `noise.list`
- `noise.get`
- `noise.open`
- `noise.save`
- `noise.validate`
- `noise.preview`
- `graph.nodeTypes`
- `command.describe`
- `tools.reload`

## Events consumed

- `ProjectFilesChanged`
- `CommandFailed`

All noise commands are public backend commands listed by `command.describe`;
this bundle needs no private path. A `.noise` asset is a serialized node graph
in the same DTO/versioning shape as a `.graph` file; saving goes through
`NoiseGraphSerializer`, which enforces the `.noise` extension and exactly one
root output node (the sampler). The palette lists the `noise.*` node types from
the shared `graph.nodeTypes` catalog. The preview panel renders the graph
through `noise.preview`, a backend command that rasterizes the root output node
into a grayscale PNG (2D slice, 3D z-slice, or stacked z-fog) and serves it as a
data URL; it re-previews debounced on edits and refreshes on save.
