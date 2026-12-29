# Tilemap tool

Built-in React tool for tilemap editing and viewport painting. It is a normal tool
bundle, not a privileged panel: copy this folder with its `tool.json` into a project's
`Tools/` directory, change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `tilemap` (stable route in `ToolHost.jsx`)
- `apiVersion`: `1`
- `surface`: `react` (tile picker and viewport painting need custom interaction)

## Commands used

- `map.list` — list scene maps (name, size, layer order, visibility, edit target) and the edit target's picker
- `map.select` / `map.setActive` — change the active map (the paint/edit target)
- `map.create` — add an empty map and make it the edit target
- `map.delete` — remove a map (never the last one); the edit target moves if needed
- `map.duplicate` — copy a map (grid, tile data, bindings, properties, origin) after the source
- `map.rename` — rename a map (unique, case-insensitive)
- `map.resize` — resize a named map's grid
- `map.reorder` — move a map in the layer order (writes `LayerOrder` for the list)
- `map.setEnabled` — toggle whether a map is drawn (visibility checkbox)
- `map.gridType.set` — set a map's grid type (`Square` / `DualGrid` / `Isometric`); keeps the W×H grid data
- `map.raycastGeometry.setEnabled` — mark a map as one raycast sector (`IsRaycastGeometry`)
- `map.sector.set` — write a raycast sector's origin, floor height, `HasCeiling` flag, and ceiling height (world px)
- `map.tile.select` — load a tile's stored row/value without writing scene data
- `map.tile.size` — apply tile size/scale and obtain the picker DTO; no binding or cell write
- `map.tile.type.set` — bind a spritesheet tile index to a tile-database row, or clear it with a blank `rowId`
- `map.tile.custom-value.set` — set the custom integer for a spritesheet tile index
- `map.paint.mode.set` — enable or disable viewport paint mode without mutating the scene
- `map.tile.value.set` — set a cell's custom integer value without changing the texture
- `command.describe` — discover the public command catalog
- `tools.reload` — reload tool bundles after a manifest change

`map.save` is deliberately not exposed; saving remains a separate project-level action.

## Events consumed

- `MapPaintModeChanged` — follow the backend-owned paint-mode gate
- `MapTileChanged` — refresh the picker and cell display after a map write
- `ToolsReloaded`
- `CommandFailed`

The `map.*` commands are registered by `Editor.Backend/Maps/MapCommands.cs`. The
picker slices the tilesheet PNG by tile size/scale and binds spritesheet indices to
rows from the map's tile `DataComponent` database. Tile type binding and custom values
are per spritesheet tile index; grid cells store the value painted from the selected
index. No `Map` or `DataComponent` instance crosses the command boundary.

Viewport click-painting intentionally has no catalog command: the frontend host routes
paint intents directly to the internal `MapToolService.Paint` primitive
(`MapPaintRoute`), which keeps the paint gate (Tile Paint mode, open Tilemap tool,
editor simulation state) as the single approval path.

## Grid types

Each map carries a `GridType` (`Engine.Core.Gameplay.MapGridType`), serialized per map
in `TileMapSerializer`; legacy YAML without the field loads as `Square`. Changing the
type keeps the W×H grid data but shifts rendered visuals and viewport picking — the
tool shows a warning while a non-Square type is active.

- **Square** — axis-aligned lattice; any rectangular tilesheet.
- **Isometric** — 2:1 diamond projection (`screenX = (x−y)·w/2`,
  `screenY = (x+y)·h/2`). Requires **2:1 diamond-authored tilesheets**; a square
  spritesheet renders skewed/overlapping. Picking inverts the projection exactly.
- **DualGrid** — display tiles offset half a tile from the logical lattice; each
  display tile resolves from the 4 surrounding logical cells
  (TL, TR, BL, BR) into the 16-slot dual layout index
  `(TL<<3)|(TR<<2)|(BL<<1)|BR` (a set bit = cell filled, i.e. non-zero custom
  value; slot 0 draws nothing). Requires a **16-slot dual tileset layout**
  (row-major slots 0–15). Painting always targets the logical cell under the
  cursor, so each edit refreshes the adjacent display tiles. Per-tile conversion
  mappings beyond this convention land with the Phase 4 rules asset.

The shared math lives in `Engine/Gameplay/MapGridMath.cs` (cell↔world, picking,
dual slots); the render system, the native paint controller, and future overlays
all consume it so projections never drift apart.
