# 20 — Pixel & Tile Art Editor Plan

Plan for a new built-in editor tool: a pixel and tile art editor (`pixel-art`) for the React editor host, built around an AI-first file format (`pixelgrid.v1`: YAML metadata + pure ASCII token grids). Status: **Plan (not implemented)**.

## 1. Objective & design philosophy

Build a fast, workable pixel and tile art editor with core pixel-art ergonomics, reusable tilesets (PyxelEdit-style tile bank + instance map), cell-grid animations with live preview, and an AI-first file format pairing structured metadata (YAML) with pure ASCII token grids so AI agents can read, generate, and patch pixel art without introducing mixels or off-palette color drift.

Key architectural rules:

- **Strict palette constraint (anti-mixel):** every pixel in every tile or cell is a single-character ASCII glyph mapped in a declared palette. Unknown characters or wrong row lengths fail validation or snap cleanly to a defined fallback — never silently inventing unapproved hex colors.
- **Dual-layer state:** fast in-memory pixel/texture buffers for smooth rendering and 60fps preview playback, backed by a canonical YAML + ASCII document model for saving, loading, and AI agent edits.
- **Deterministic validation & round-tripping:** loading a `.pxgrid.yaml` (or `.yaml`) file, editing it, and saving it back must preserve unedited cells, palette entries, tile IDs, and animation definitions cleanly.
- **Vertical-slice delivery:** implement in self-contained milestones so each phase compiles, runs, and is testable before adding the next layer.

## 2. Context

- **Active editor:** React host (`Engine.Frontend` + `Editor.Backend`). WinForms (`Editor/`) is frozen — this tool does not touch it (the WinForms Pyxel import stub remains as-is).
- **Pattern to copy:** the `sprite-editor` built-in: `Engine.Frontend/tools/builtins/sprite-editor/` (`tool.json` + `README.md`) + `Engine.Frontend/frontend/src/components/SpriteEditorTool.jsx`, with backend commands in `Editor.Backend/Spritesheets/` registered in `Engine.Frontend/Host/EditorBackendHost.cs` (~line 149 block).
- **Asset flow:** a PNG written to `Content/Assets/Textures/` is picked up automatically by the `DynamicBuilder` auto-build on project open / `build.run`; no `.mgcb` work is needed. A spritesheet PNG + a `.sprsheet` YAML under `Content/Assets/Spritesheets/` binds directly to `SpriteComponent.SpriteSheetPath` and can be sliced in the existing SpriteEditor.
- **Export path already exists:** `files.import {relativePath, contentBase64}` (`Editor.Backend/Files/ProjectFileCommands.cs:163-174`) accepts any project-relative path, emits `ProjectFilesChanged`, and refreshes the Assets browser. Plain sprite export needs no new backend code; only spritesheet export needs a new command (it also generates the `.sprsheet`).
- **Format location:** the `pixelgrid.v1` parser/validator/serializer lives in `Editor.Backend` (YamlDotNet is already the repo standard, see [03-projects-and-serialization.md](03-projects-and-serialization.md)); the React canvas consumes camelCase DTOs over the bridge, never engine types.

Boundary rules that apply (see [08-react-editor-boundary.md](08-react-editor-boundary.md)): `Engine.Frontend` must not reference `Engine.Core`/`Engine.Content`; no engine types over the bridge (camelCase DTO records only); asset-file commands use `MutatesScene: false` and emit `ProjectFilesChanged`; handlers stay fast (synchronous Photino thread); use `ProjectLayout`/session root helpers, never hardcoded paths.

## 3. Canonical file format (YAML + ASCII grids)

A single YAML document (`format: pixelgrid.v1`) where `palette` maps single ASCII characters to hex RGB strings (or `null` for transparent), and cells / tiles store rows of equal-length ASCII strings.

### Schema specification

- `format: string` (`"pixelgrid.v1"`)
- `name: string` identifier for the asset
- `cell_size: [width, height]` in pixels (positive integers)
- `grid_size: [cols, rows]` in cells (optional if `cells` lists explicit IDs)
- `palette: map of <1-char-token>: "#RRGGBB" | null`
  - Reserve `.` for transparent when possible, or allow any non-whitespace single ASCII character (`a-z`, `A-Z`, `0-9`, symbols like `.`, `#`, `+`, `*`, `@`, `-`).
  - Disallow multi-character tokens, spaces inside rows, and duplicate hex assignments unless explicitly intended.
- `tiles` (optional reusable tile bank):
  - `id`: unique string or integer (e.g., `0`, `"grass_a"`)
  - `size: [width, height]` (defaults to `cell_size`)
  - `rows`: array of `height` strings, each of exact length `width`
- `tilemap` (optional map/sheet placements referencing tiles):
  - `cols`, `rows`: dimensions in tiles
  - `cells`: array of `{ "x": int, "y": int, "tile": <id>, "flip_x": bool, "flip_y": bool, "rot90": int }` where `rot90` is 0, 1, 2, or 3 (clockwise 90° steps)
- `cells` (direct cell grid / sprite frames):
  - `id`: integer cell index (`0..N-1`, scanning left-to-right, top-to-bottom)
  - `rows`: array of `height` strings, each of exact length `width`
- `animations: map of <anim_name>`:
  - `range: [start_cell_id, end_cell_id]` (inclusive) **OR** `frames: [cell_id, ...]`
  - `fps: number` (e.g., 8) or `frame_ms: integer`
  - `loop: "loop" | "ping_pong" | "once"`

### Example document

```yaml
format: pixelgrid.v1
name: slime_and_moss
cell_size: [8, 8]
grid_size: [4, 1]
palette:
  .: null
  k: "#181425"
  d: "#265c42"
  m: "#3e8948"
  h: "#63c74d"
  r: "#b13e53"
  p: "#ef7d57"
tiles:
  - id: moss_top
    rows:
      - "kkkkkkkk"
      - "khhhhhhk"
      - "kmmmmhhk"
      - "kddddddk"
      - "kddddddk"
      - "kddddddk"
      - "kddddddk"
      - "kkkkkkkk"
tilemap:
  cols: 2
  rows: 1
  cells:
    - { x: 0, y: 0, tile: moss_top, flip_x: false, flip_y: false, rot90: 0 }
    - { x: 1, y: 0, tile: moss_top, flip_x: true, flip_y: false, rot90: 0 }
cells:
  - id: 0
    rows:
      - "........"
      - "..kkkk.."
      - ".krrrrk."
      - "krrpprrk"
      - "krrrrrrk"
      - "kddrrddk"
      - ".kkkkkk."
      - "........"
  - id: 1
    rows:
      - "........"
      - "........"
      - "..kkkk.."
      - ".krrrrk."
      - "krrpprrk"
      - "krrrrddk"
      - ".kkkkkk."
      - "........"
animations:
  hop:
    range: [0, 1]
    fps: 4
    loop: ping_pong
```

### Validation & agent-edit contract

A strict parser/validator module (`loadDocument`, `validateDocument`, `toYaml`, `renderCellToBuffer`) shared by the editor and any AI agent tooling:

- Check dimensions: every string in `rows` must have length `width`, and there must be `height` rows.
- Check tokens: every character in `rows` must exist as a key in `palette`.
- Check animation indices: every referenced cell ID must exist in `cells`.
- Error reporting: return structured validation errors with `{ path, line, cell_id, row_index, col_index, message }` so an AI agent can fix exact lines/rows without guessing.

## 4. Core data model & editor architecture

### Core types

- `PaletteEntry`: token (1 char), color (RGBA struct or `null` for transparent), optional name.
- `PixelGrid`: width, height, tokens (1D `char[]` of length `width * height` in row-major order).
- `TileDefinition`: id, grid: `PixelGrid`.
- `TilePlacement`: x, y, tileId, flipX, flipY, rot90.
- `CellFrame`: id, grid: `PixelGrid`.
- `AnimationClip`: name, cellIds (expanded from `range` or `frames`), fps, loopMode.
- `DocumentState`: name, cellWidth, cellHeight, palette, tiles, tilemap, cells, animations, activeLayerMode (`"cells"` or `"tilemap"`).

### Viewport & drawing ergonomics

- **Camera & zoom:** pan (middle-mouse or space+drag) and integer/fractional zoom with nearest-neighbor sampling only — never bilinear blur on pixel art.
- **1:1 preview pane:** always-visible actual-size (1x) preview of the active cell/tile and active animation.
- **Guides:** toggleable 1px pixel grid (auto-hidden when zoomed too far out), cell boundary grid, and optional horizontal/vertical symmetry axes.
- **Tools:**
  - Pencil (1px hard edge + optional pixel-perfect corner cleanup pass that removes redundant L-corner pixels on strokes)
  - Eraser (writes transparent token `.` or active background token)
  - Eyedropper (picks token under cursor, switches back to prior tool)
  - Flood fill (contiguous span fill using the active token)
  - Rectangle / Line (Bresenham line and hollow/filled rectangle in active token)
  - Selection (rect select, move selection contents, copy/paste, flip H/V, rotate 90°)
- **Undo/redo:** command stack storing before/after snapshots or diffed cells/tiles so strokes, fills, pastes, tile edits, and animation changes all undo cleanly.

### PyxelEdit-style tileset & cell animation features

- **Tileset panel:**
  - Add new tile from blank or from current cell selection.
  - Click a tile to select it for painting onto the tilemap, with flipX, flipY, and rot90 shortcuts (`X`, `Y`, `R`).
  - Editing a tile updates every `TilePlacement` referencing that tileId immediately. Include a "Detach / Make Unique" action that clones the tile into a new ID for that placement.
- **Cell grid & animation panel:**
  - View and select cells by index (`0`, `1`, `2`...) on the sheet/grid.
  - Create/edit animations by setting start_cell, end_cell (or explicit frame list), fps, and loop mode.
  - Live animation preview player with Play/Pause, step prev/next, FPS slider, and optional onion skin (faint tint of previous/next frame).

### Export pipeline

- **YAML save/load:** read and write the canonical `.yaml` format.
- **PNG export:** render individual cells, tilemap composite, or packed sprite sheet (horizontal strip, vertical strip, or grid) to PNG using nearest-neighbor pixel buffers. Single-sprite export reuses `files.import`; spritesheet export uses a new backend command that also generates the `.sprsheet`.

## 5. Implementation phases

Implement in this order and verify each phase before moving to the next:

1. **Phase 1 — Schema, parser & validator (`Editor.Backend/PixelArt/`)** — `pixelgrid.v1` YAML parser, validator, serializer, and range/frames animation expander. Unit tests covering valid grids, wrong row widths, unknown palette tokens, out-of-range animation cell IDs, and round-trip YAML serialization.
2. **Phase 2 — Canvas & core pixel tools (`Engine.Frontend`)** — tool shell & registration (`tools/builtins/pixel-art/tool.json` + `README.md`, `PixelArtTool.jsx` mapped in `ToolHost.jsx` ~line 50; update `Engine.Frontend.Tests/BuiltInToolManifestTests.cs:17` + a bundle contract test modeled on `AssetsBrowserBundleTests.cs`). Pan/zoom nearest-neighbor canvas, 1:1 preview, pixel/cell grid toggle, palette swatch selector, and Pencil (with pixel-perfect toggle), Eraser, Eyedropper, Flood Fill, Line/Rect, Selection, and Undo/Redo. Support loading and saving `.yaml` files and exporting PNGs.
3. **Phase 3 — Reusable tileset & tilemap** — tiles bank and tilemap grid with flipX, flipY, rot90, live master-tile updates, and "Make Unique". Persist tiles and tilemap cleanly in the YAML schema.
4. **Phase 4 — Cell animations & live preview** — cell-range (`start_cell` to `end_cell`) and frame-list animation definitions, FPS/loop controls, live playback preview, and onion skinning.
5. **Phase 5 — Agent-friendly editing helpers** — clean CLI/file/programmatic helpers to validate a YAML file, list palette tokens & cell IDs, patch or replace specific cells/tiles/animations, and re-render preview PNGs so an AI agent can inspect its own edits visually and structurally.

## 6. Acceptance criteria (done checklist)

- [ ] A `pixelgrid.v1` YAML file with ASCII rows and a palette map loads, validates, renders accurately, and saves back without losing data or inventing mixels.
- [ ] Invalid row lengths or unmapped palette characters produce clear, actionable validation errors.
- [ ] Drawing tools (Pencil with pixel-perfect option, Eraser, Eyedropper, Flood Fill, Selection, Undo/Redo) work smoothly with nearest-neighbor zoom and PNG export.
- [ ] Reusable tiles update all placed instances on edit, support flipX/flipY/rot90, and allow detaching a single instance as unique.
- [ ] Cell animations defined by start/end cell range play back in a live preview with FPS, loop mode, and onion skinning.

## 7. Out of scope

Layers (single buffer per cell/tile), blend modes, layer groups/multi-select, floating selection layers, Lospec palette import, WinForms parity, autosave-to-disk source format beyond the canonical `.yaml` document.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [03-projects-and-serialization.md](03-projects-and-serialization.md) · [08-react-editor-boundary.md](08-react-editor-boundary.md) · [09-build-and-content.md](09-build-and-content.md)
