# Database tool

Built-in React tool for viewing and editing the active scene's YAML-backed data assets.
It is a normal tool bundle, not a privileged panel: copy this folder with its
`tool.json` into a project's `Tools/` directory, change `id` and `title`, then run
`tools.reload`.

## Manifest

- `id`: `database`
- `apiVersion`: `1`
- `surface`: `react` (row/card editing needs custom interaction)
- `defaultGeometry`: `900x520` at the origin
- `minWidth`/`minHeight`: `720x420` native floor

Saved geometry smaller than the floor is clamped before a native window is created.

The React body lives in `frontend/src/components/DatabaseTool.jsx` and is routed by
the stable `database` id. `views.json` documents the row grid for manifest tooling;
the interactive surface is React. Editing happens directly in the selected row's
inline cells, which commit on Enter or blur.

## Commands used

- `database.list` — list live databases and concrete `DataComponent` row types
- `database.describe` — read exposed fields and DTO row values for one database
- `database.create` — create and save a named database for a chosen concrete type
- `database.row.add` — add a row with a generated `AssetID`
- `database.row.set` — edit an exposed field while preserving row identity
- `database.row.remove` — remove a row by `AssetID`
- `database.save` — save through `DatabaseSerializer.SaveDatabase` and verify the round-trip

## Events consumed

- `DatabaseChanged`
- `CommandFailed`

All commands are public backend commands listed by `command.describe`; no private
path or raw engine object is used. `[DatabaseIgnore]`, `[Browsable(false)]`, and
identity fields are filtered out of the DTO schema and values, so they are never
offered as editable values in the grid. Engine serialization is unchanged.
