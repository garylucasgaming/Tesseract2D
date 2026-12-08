# Tilemap Editor & Tilemap System — Refactor Plan

Planning document for the Tilemap tool refactor. This doc records the agreed scope, the decisions locked in during planning, and the phase-by-phase implementation arc. It is a plan, not a status source: subsystem status lives in `docs/00-status-and-scope.md`, and active queue items should be created in `docs/15-beta-todo.md` as phases are picked up.

## Current state (verified anchors)

- The Tilemap tool is a React tool bundle at `Engine.Frontend/tools/builtins/tilemap/` with UI in `Engine.Frontend/frontend/src/components/TilemapTool.jsx`; backend commands in `Editor.Backend/Maps/MapCommands.cs` (9 `map.*` commands) implemented by `Editor.Backend/Maps/MapToolService.cs`.
- A scene already holds a **list** of maps: `BindingList<Map>` in `Engine/ECS/GameScene.cs:39`, with `ActiveMap` and `ActiveMapIndex` serialized in `Engine/Serialization/SceneSerializer.cs:32-33`. Each map is its own YAML file via `Engine/Serialization/TileMapSerializer.cs`.
- `Engine/Gameplay/Map.cs` has `LayerOrder`, `IsEnabled`, `MapName`, `TileProperties`, and a per-cell `TileDataGrid` of cloned `DataComponent`s (`Map.cs:69`); `TileMapRenderSystem` sorts draws by `LayerOrder` and already skips `!IsEnabled` maps (`Engine/Gameplay/TileMapRenderSystem.cs:32`).
- **The tool only exposes the active map** — all `MapToolService` reads/writes go through `RequireActiveScene().ActiveMap`.
- **No autotiling and no tile animation exist** anywhere; tiles are static single source-rect draws (`TileMapRenderSystem.cs:75-81`).
- **No isometric / dual-grid support exists**; the render loop is a pure square projection and viewport picking is floor-division in `Engine.Frontend/Viewport/ViewportTilePaintController.cs:77-79`.
- `TileDataComponent.hasCollider` (`Engine/ECS/Components/TileDataComponent.cs:47`) is serialized and tested but **inert**: nothing in the runtime reads it.
- The editor backend has undo infrastructure (`UndoStack` in `Editor.Backend/Commands/CommandDispatcher.cs:17`), but map commands are not undoable.
- `Engine/Gameplay/Map.cs` has **no world transform/offset** — maps render at the world origin unconditionally.
- The viewport has an overlay/gizmo pipeline (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs` with `DrawSelectionOverlay`, `DrawCameraFovOverlays`, `ViewportOverlayPolicy`, `DrawLine` at :299) and `ViewportToolModes.TilePaint` already exists.
- `Engine/Runtime/GameEvent.cs:16` exists and can be referenced from tile data.

## Decisions locked in during planning

1. **Multi-map semantics:** one *editable* map (paint target) + N *visible* maps drawn in `LayerOrder` order. Painted edits land on the edit target only. (`ActiveMapIndex` remains the serialized edit target; the visibility set is serialized additionally.)
2. **"Paint grid cell" is removed** (button + `map.tile.paint` command); the underlying `MapToolService.Paint` primitive is retained as the internal write path for viewport painting and smart tiling.
3. **Smart tiling model:** blob template with derived rules + manual override list, 4-direction and 8-direction supported per family.
4. **Rules & tile animations live in a separate asset file** (tileset rules asset referenced by maps), not in map YAML and not in the tile database.
5. **Grid types:** Square (default), DualGrid, Isometric — engine-side projection math, serialized per map.
6. **Tiled (.tmx) import is deferred** to post-beta (object layers / properties / custom fields make it a full integration project).
7. **Pathfinding is its own future pass** — not part of this refactor.
8. **Tags are data only** — nothing in `Engine.Core` interprets tag semantics; consumers (scripts, GameEvents, collision, pathfinding) read them.

---

## Phase 1 — Trim + tilemap collection management

**1a. Remove "Paint grid cell"**
- Delete the button, X/Y grid inputs, and `paintCell` callback in `TilemapTool.jsx` (~:27-28, :167-174, :297-307).
- Remove the `map.tile.paint` command (`Editor.Backend/Maps/MapCommands.cs:122-129`). Keep `MapToolService.Paint` as the internal primitive.
- Update `Engine.Frontend.Tests/TilemapBundleTests.cs`, `ViewportTilePaintRouterTests.cs`, `Editor.Backend.Tests/MapCommandsTests.cs`.

**1b. Map list management in the tool**
- New commands: `map.create`, `map.delete`, `map.duplicate`, `map.rename`, `map.resize`, `map.setActive`, `map.reorder` (writes `LayerOrder`), `map.setEnabled` — operating on the scene map list (`GameScene.cs:249-274` add/remove/lookup already exists).
- Tool UI: replace the single dropdown with a map list panel (select = edit target, checkbox = visible, drag = layer order, +/duplicate/rename/delete).
- Serialization: add the visibility set to `SceneDataDto` in `Engine/Serialization/SceneSerializer.cs`. Backup saved projects under `D:\GameDevelopment\TestFolderEngine\TestProject\` before schema changes; use scratch copies for round-trip tests.

**1c. Per-map origin offset**
- Add a world-space `Origin` (and optional scroll factor for parallax layers) to `Map`, serialized in `TileMapSerializer`.
- `TileMapRenderSystem` adds the offset to dest rects; `ViewportTilePaintController` accounts for it when picking.

## Phase 2 — Grid types (Square / DualGrid / Isometric)

- New `MapGridType` enum + `GridType` property on `Map`, serialized in `TileMapSerializer`.
- New grid-math abstraction (e.g. `MapGridMath` in `Engine.Gameplay`) with per-type implementations of cell→world, world→cell, and neighbor enumeration:
  - **Square:** current math.
  - **Isometric:** diamond projection `screenX = (x−y)*tileW/2, screenY = (x+y)*tileH/2` (2:1 tilesheets) and its inverse for picking.
  - **DualGrid:** display tiles offset by half a tile, each resolved from the 4 surrounding logical cells (16 combinations → 16-slot dual tileset layout); picking targets corner-logical cells.
- `TileMapRenderSystem` and `ViewportTilePaintController`/`ViewportTilePaintRouter` consume the projection instead of hardcoded math; router `Configure` gains the grid type.
- Tool UI: grid type selector in the map panel; changing type keeps grid data (still a W×H int grid) with a warning that visuals/picking shift.
- Note: isometric requires diamond-authored (2:1) tilesets; dual-grid requires a 16-slot dual tileset layout (or a conversion mapping in the rules asset).

## Phase 3 — Viewport gizmo pack + painting UX

**3a. Gizmos** (new overlay class called from `FrontendViewportRenderer`, gated by `ViewportOverlayPolicy` + tile-paint mode; all geometry from `MapGridMath`):
- **Tilemap grid** whenever paint mode is enabled — square lattice / iso diamond lattice / dual-grid half-offset grid with logical-corner markers. Layer-aware colors (theme tokens): edit target strong, other visible maps faint, edit-target bounds outlined.
- **Hover/brush:** hovered-cell fill + outline, selected-tile ghost in the hovered cell, erase indication; dual-grid ghost of the *resulting display tile* under the cursor.
- **Feedback:** per-map origin badges for non-target visible maps; optional painted-cell flash.
- Camera culling: only emit lines for the visible region (large maps otherwise mean thousands of line draws per frame).
- Wiring: extend the `MapTileChanged`/`MapPaintModeChanged` DTOs with grid type, map bounds, origin, and the visible-map list so the overlay never reaches into scene objects directly.

**3b. Painting UX**
- **Undo/redo** for tilemap edits: grid snapshots coalesced per stroke, wired into the existing `UndoStack`.
- **Tool set:** rectangle fill, flood fill, line tool, eyedropper (click a viewport cell to select its tile), eraser, brush size 1–4 — all built on projected cell-picking.
- **Selection + copy/paste stamp:** marquee region, copy, paste as a ghost stamp.

**3c. Per-cell data editing**
- Expose `TileDataComponent` fields (tile type, `hasCollider`, later GameEvent field, tags, custom fields) in the tool's tile value editor panel — edit while painting, no database-viewer round-trip.
- **Tag palette authoring** lives here: tile database is the tag registry; per-cell editor offers autocomplete from the palette, new tags register on creation. Per-tile-type default tags in the database view with per-cell overrides.

## Phase 4 — Smart tiling

- **Ruleset asset** (separate file, referenced by maps): per family — `familyName` (keyed by the existing `TileProperties` custom values), `matchMode` (`dir4`, `dir8`, `dual`), `templateRegion` (sheet x/y/w/h covering 16 or 47 slots in the standard blob layout), `overrides` (neighbor-condition → sheet tile index, evaluated first), plus dual-grid 16-slot template support.
- Engine-side resolver class in `Engine.Gameplay` (no editor deps), serialized via existing serializer patterns.
- Tool authoring UI: create family, pick match mode, drag-select the template region on the tilesheet preview, edit overrides with per-direction checkboxes + sheet cell picker; preview which sheet tile serves which neighbor configuration.
- Painting integration: painting/erasing with a smart-brushed family resolves the target cell, then re-resolves the affected neighbors (8 or 4) and emits `MapTileChanged` per updated cell. Erase triggers neighbor re-resolution too.
- **Random tile variants** fold into brush resolution: after the smart tile resolves, pick from a weighted set of sheet variants (uses the `TileProperties` custom-value mechanism).

## Phase 5 — Animated tiles

- Animation definitions in the rules asset: per sheet tile index — `frames[]` (sheet cell indices), `fps`, `loop` (mirrors `AnimationComponent`'s shape, `Engine/ECS/Components/AnimationComponent.cs:32-65`, but tile-scoped).
- Tool UI: "animate this tile" in the tile value editor → frame sequence picker, fps slider, loop toggle, inline animated preview in the tilesheet grid (CSS).
- Runtime: `TileMapRenderSystem` gains a global animation clock (all water animates in sync; no per-cell state, zero extra grid memory) and swaps source rects per frame. Projection-agnostic — only dest rects change.

## Phase 6 — Tilemap runtime systems

- **Chunked render caching:** bake static chunks to render targets, redraw only dirty chunks on edit. Perf headroom for large, layered maps.
- **Tilemap collider generation** (consumes the currently-inert `hasCollider`): build a solid-cell mask from `TileDataGrid`, greedily merge adjacent solid cells into maximal rectangles, emit one fixture per merged rectangle on a single tilemap collider entity (typical level collapses from thousands of boxes to dozens of rects). Must be **incremental**: on paint/erase, recompute only the dirty region and patch affected fixtures. Map-level "collision enabled" switch.
- **TileDataComponent extensions:** `GameEvent` reference field + a `Trigger(scene, x, y)` helper in `Engine.Gameplay`; `List<string> Tags` field.
- **Tag query API (engine-side):** `Map.GetCellsWithTag(tag)` / `Map.FirstCellWithTag(tag)` enumerating `TileDataGrid`. Tags are data only; GameEvents, collision, and future pathfinding read them, nothing in `Engine.Core` interprets them.

## Backlog (post-beta)

- **Tiled (.tmx/.tsx) import** (export later) — deferred deliberately; object layers, per-object properties, and custom fields make it a full integration project.
- **Tilemap pathfinding pass** — own algorithm, reads tags/collision data.
- **Marching-squares colliders** — upgrade from greedy rects for slopes, iso diamonds, dual-grid shapes.

## Verification touchpoints

- Tests: `Engine.Frontend.Tests/TilemapBundleTests.cs`, `ViewportTilePaintRouterTests.cs`, `Editor.Backend.Tests/MapCommandsTests.cs`, `Engine.Tests` (animation resolver pattern per `AnimationTests.cs`, serialization round-trips).
- Serialization changes require the `t2d-serialization-verify` workflow; back up saved projects under `D:\GameDevelopment\TestFolderEngine\TestProject\` before schema changes and use scratch copies for destructive round-trip tests.
- Builds: affected `.csproj` with .NET 8 (`-v q --nologo --no-restore`), not the full solution.
