# Inspector tool

Example built-in bundle for component property editing. It is a normal tool bundle,
not a privileged panel: copy this folder with its `tool.json` into a project's `Tools/`
directory, change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `inspector`
- `apiVersion`: `1`
- `surface`: `react` (property cards need custom interaction, so no declarative views)

## Commands used

- `component.add`
- `component.remove`
- `component.types.list`
- `property.describe`
- `property.get`
- `property.set`
- `audio.preview`
- `audio.stopPreview`
- `assets.keys`
- `spritesheet.keys`
- `tools.open`

## Events consumed

- `SelectionChanged`
- `SceneHierarchyChanged`
- `PropertyChanged`
- `CommandFailed`

All ten commands are public backend commands listed by `command.describe`; this
bundle needs no private path. The React property cards and `GameEvent` wiring are
implemented in the Inspector tool body. Audio cards get preview/stop buttons that
dispatch `audio.preview`/`audio.stopPreview` (editor-only preview voices; never a
scene mutation).
