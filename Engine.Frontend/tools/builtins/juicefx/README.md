# JuiceFX tool

Built-in tool window for authoring node-based sprite shader graphs
(`.shaderfx`): a palette filtered to the `shader.*` node types, canvas node
editing, a right panel with the compiled preview (checker or an optional input
texture), parameter values, the generated HLSL viewer, and node-mapped
diagnostics. It is a normal tool bundle: copy this folder with its `tool.json`
into a project's `Tools/` directory, change `id` and `title`, then run
`tools.reload`.

## Manifest

- `id`: `juicefx`
- `apiVersion`: `1`
- `surface`: `react` (the canvas, preview, and diagnostics need a custom body)
- `dock`: `center`
- `permissions`: `files:read` + `files:write` (saving writes the `.shaderfx`
  asset and the generated `Effects/JuiceFX/<name>.fx` through the save gate;
  the preview itself only reads)

## Commands used

- `juicefx.list`
- `juicefx.get`
- `juicefx.open`
- `juicefx.save`
- `juicefx.validate`
- `juicefx.delete`
- `juicefx.preview`
- `graph.nodeTypes`
- `assets.keys`
- `files.createScript`
- `command.describe`
- `tools.reload`

## Events consumed

- `ProjectFilesChanged`
- `CommandFailed`

`juicefx.save` validates the graph, emits the pixel-only HLSL, temp-compiles
it in-process (same pipeline as the project build, never an `mgfxc` spawn), and
only then writes the `.shaderfx` plus the generated `.fx` — a failing graph
never overwrites existing files; its diagnostics (mapped back to node ids) are
listed instead. `juicefx.preview` runs the same emit + temp compile in memory
and renders the compiled bytes on the host's viewport device through the same
RenderTarget→PNG data-URL path as `shader.preview.render`; preview never writes
project files. The `New Shader Graph` entry seeds a project file from the
repository Unlit template via `files.createScript` (kind `ShaderGraph`).
