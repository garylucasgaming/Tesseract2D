# CurveEditor tool

Built-in tool window for authoring evaluable curves: it writes the engine-owned
`.curve` assets under the project's Curves assets folder
(`Content/Assets/Curves`), one curve per file. It is a normal tool bundle: copy
this folder with its `tool.json` into a project's `Tools/` directory, change
`id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `curve-editor`
- `apiVersion`: `1`
- `surface`: `react` (the draggable-key canvas needs custom interaction)
- `dock`: `center`
- `permissions`: `files:read`, `files:write`

## Commands used

- `curve.list`
- `curve.get`
- `curve.save`
- `command.describe`
- `tools.reload`

## Events consumed

- `ProjectFilesChanged`
- `CommandFailed`

All five commands are public backend commands listed by `command.describe`; this
bundle needs no private path. Curves are asset files only: nothing in the tool
applies to the live scene. Components bind a curve through a `[Curve]`-widget
string field (a `.curve` asset key without extension) and sample it with
`Engine.Core.Runtime.Curve.Evaluate`. Keys hold a time/value pair plus the
segment mode out of the key (`Linear`, `MonotoneCubic`, `Smooth`, or the
curve-level default); double-click the canvas to add a key. `curve.save` emits
`ProjectFilesChanged` so the Assets browser refreshes.
