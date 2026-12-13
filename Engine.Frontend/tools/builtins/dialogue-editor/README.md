# Dialogue tool

Built-in tool window for authoring branching dialogue: it writes engine-owned
`.graph` assets under the project's Graphs folder (one graph per file) and
binds each graph to a database of dialogue rows. It is a normal tool bundle:
copy this folder with its `tool.json` into a project's `Tools/` directory,
change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `dialogue-editor`
- `apiVersion`: `1`
- `surface`: `react` (the pan/zoom node canvas needs custom interaction)
- `dock`: `center`
- `permissions`: `files:read`, `files:write`, `database:read`, `database:write`

## Commands used

- `dialogue.list`
- `dialogue.open`
- `dialogue.save`
- `dialogue.validate`
- `dialogue.nodeTypes`
- `dialogue.databases`
- `dialogue.rows`
- `dialogue.rowSchema`
- `dialogue.row.set`
- `dialogue.sampleDatabase`
- `command.describe`
- `tools.reload`

## Events consumed

- `ProjectFilesChanged`
- `DatabaseChanged`
- `CommandFailed`

All dialogue commands are public backend commands listed by `command.describe`;
this bundle needs no private path. The node types are declarative
`Editor.Backend/Graphs/NodeTypes/dialogue.*.nodetype.yaml` descriptors, shared
with the generic GraphEditor. A line node stamps one `choice{i}` flow output per
entry on its bound row's `Choices` list; legacy `dialogue.choice` nodes convert
into row choices when the graph is opened. Row edits in the node panel go through
`dialogue.row.set`, which applies the database tool's save-verify guard and
emits `DatabaseChanged` so the Database tool refreshes.

`sample/DialogueLines.database` is a `DialogueLineDataComponent` database. The
toolbar's **Sample database** button copies it into the project's Databases
folder through `dialogue.sampleDatabase`; nothing is written until that command
runs. Runtime playback is stepped through `DialogueRunnerComponent`
(`Start` / `Advance` / `Choose`), not a per-frame system.
