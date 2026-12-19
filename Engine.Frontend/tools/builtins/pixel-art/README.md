# Pixel Art tool

Built-in tool window for authoring `pixelgrid.v1` pixel-art documents: it edits
the ASCII token grids and palette maps under the project's PixelArt assets
folder (`Content/Assets/PixelArt`) and exports nearest-neighbor PNGs into
`Content/Assets/Textures`. It is a normal tool bundle: copy this folder with
its `tool.json` into a project's `Tools/` directory, change `id` and `title`,
then run `tools.reload`.

## Manifest

- `id`: `pixel-art`
- `apiVersion`: `1`
- `surface`: `react` (the pixel canvas, palette strip, and selection tools need
  custom pointer interaction)
- `dock`: `center`
- `permissions`: `files:read`, `files:write`

## Commands used

The React editor drives its editor commands (including the Lospec-style
palette import/export); the Phase 5 agent helpers
(`pixelart.info` … `pixelart.validateFile`) are backend commands for AI agents
and CLI callers, declared in the same manifest:

- `pixelart.list`
- `pixelart.get`
- `pixelart.create`
- `pixelart.save`
- `pixelart.validate`
- `pixelart.exportPng`
- `pixelart.listPalettes`
- `pixelart.importPalette`
- `pixelart.savePalette`
- `pixelart.info`
- `pixelart.patchCell`
- `pixelart.patchTile`
- `pixelart.patchAnimation`
- `pixelart.patchPalette`
- `pixelart.renderPreview`
- `pixelart.validateFile`

## Events consumed

- `ProjectFilesChanged`

All sixteen commands are public backend commands listed by `command.describe`;
this bundle needs no private path. Documents are asset files only: nothing in
the tool applies to the live scene. Editing mutates the active cell's token
rows in memory (with a per-cell undo/redo stack); `pixelart.save` validates
first and writes the whole document, emitting `ProjectFilesChanged` so the
Assets browser refreshes. `pixelart.exportPng` renders a cell or the packed
horizontal cell sheet to PNG under the Textures folder, where the
DynamicBuilder picks it up; exports read the saved document, so unsaved edits
are saved first. The palette import/export commands read and write
`Content/Assets/PixelArt/Palettes/`: `pixelart.listPalettes` lists palette
files (`.hex`, `.gpl`, `.pal`, `.json`), `pixelart.importPalette` parses a
Lospec palette-list slug (fetched backend-side; the webview is CSP-blocked),
a project palette file, or a project PNG, and `pixelart.savePalette` writes a
Lospec `.hex` file. The tileset/tilemap and animation panels of the
`pixelgrid.v1` model arrive in later phases; the document state this tool
holds already carries `tiles`, `tilemap`, and `animations` untouched.
