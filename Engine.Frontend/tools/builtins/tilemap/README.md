# Tilemap tool

Built-in React tool for tilemap editing and viewport painting. It is a normal tool
bundle, not a privileged panel: copy this folder with its `tool.json` into a project's
`Tools/` directory, change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `tilemap` (stable route in `ToolHost.jsx`)
- `apiVersion`: `1`
- `surface`: `react` (tile picker and viewport painting need custom interaction)

## Commands used

- `map.list` — list scene maps and the active map
- `map.select` — change the active map
- `map.tile.select` — load a tile's stored row/value without writing scene data
- `map.tile.size` — apply tile size/scale and obtain the picker DTO; no binding or cell write
- `map.tile.type.set` — bind a spritesheet tile index to a tile-database row, or clear it with a blank `rowId`
- `map.tile.custom-value.set` — set the custom integer for a spritesheet tile index
- `map.paint.mode.set` — enable or disable viewport paint mode without mutating the scene
- `map.tile.paint` — store the selected row id/value in a map cell
- `map.tile.value.set` — set a cell's custom integer value without changing the texture
- `command.describe` — discover the public command catalog
- `tools.reload` — reload tool bundles after a manifest change

`map.save` is deliberately not exposed; saving remains a separate project-level action.

## Events consumed

- `MapPaintModeChanged` — follow the backend-owned paint-mode gate
- `MapTileChanged` — refresh the picker and cell display after a map write
- `ToolsReloaded`
- `CommandFailed`

The nine `map.*` commands are registered by `Editor.Backend/Maps/MapCommands.cs`. The
picker slices the tilesheet PNG by tile size/scale and binds spritesheet indices to
rows from the map's tile `DataComponent` database. Tile type binding and custom values
are per spritesheet tile index; grid cells store the value painted from the selected
index. No `Map` or `DataComponent` instance crosses the command boundary.
