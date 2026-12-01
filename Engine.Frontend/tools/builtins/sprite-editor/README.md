# SpriteEditor tool

Built-in tool window for slicing spritesheets: it authors the engine-owned
`.sprsheet` assets under the project's Spritesheets assets folder
(`Content/Assets/Spritesheets`). It is a normal tool bundle: copy this folder
with its `tool.json` into a project's `Tools/` directory, change `id` and
`title`, then run `tools.reload`.

## Manifest

- `id`: `sprite-editor`
- `apiVersion`: `1`
- `surface`: `react` (the grid canvas and slice table need custom interaction)
- `dock`: `center`
- `permissions`: `files:read`, `files:write`

## Commands used

- `spritesheet.list`
- `spritesheet.get`
- `spritesheet.save`
- `spritesheet.previewTexture`
- `spritesheet.textures`
- `command.describe`
- `tools.reload`

## Events consumed

- `ProjectFilesChanged`
- `CommandFailed`

All seven commands are public backend commands listed by `command.describe`; this
bundle needs no private path. Sheets are asset files only: nothing in the tool
applies to the live scene. Sprites bind a sheet through
`SpriteComponent.SpriteSheetPath` and consume cells by row-major index
(`SpriteComponent.SliceIndex`); animation components drive slices from the same
sheet. Texture preview is PNG-only in Alpha; non-PNG keys report an issue and
stay grid-editable. `spritesheet.save` emits `ProjectFilesChanged` so the Assets
browser refreshes.
