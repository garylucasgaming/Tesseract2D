# React Tool UX Follow-ups — Design

**Status:** Approved and implemented — 2026-11-28
**Scope:** tilemap tile-type sync, adaptive panel scrolling, hierarchy sibling reorder
**Out of scope:** live engine viewport (A12), native minimum-size declarations, compact-density redesign, WinForms feature additions, `Engine.Core` behavior changes, scene/entity DTO changes, manifest schema changes.

## Decisions from the human partner

1. **Tilemap:** follow the WinForms editor's data path. The active scene's `Map` owns the tile data; the backend reads that map and exposes only the commands needed to select a tile and edit its bindings. React must not infer or cache tile types on its own.
2. **Panel scrolling:** bounded height plus a visible bottom edge only. Do not add native minimum sizes and do not redesign the compact breakpoint.
3. **Hierarchy order:** store sibling order in editor user settings, not in the scene file. It is a design/layout preference, not scene data.
4. **Reorder gesture:** drop between rows to reorder. Dropping onto a row keeps the current reparent behavior.

## Root causes

### 1. Tilemap tile type does not follow the selected tile

WinForms reads the scene's map directly:

- `GameScene.ActiveMap` is the authoritative map (`Engine/ECS/GameScene.cs:40-48`).
- `Map.TileIndexDataDictionary` maps a tilesheet index to the assigned `DataComponent` row (`Engine/Gameplay/Map.cs:183-193`); `Map.TileProperties` maps the same index to a custom integer (`Engine/Gameplay/Map.cs:106-112`), and `GetCustomValueForTile` supplies the paint value (`Engine/Gameplay/Map.cs:348-355`).
- Selecting a cell restores the stored numeric value and matches the stored component by `AssetID`/display name with change suppression so no write occurs (`Editor/Form1.cs:2024-2084`). Changing the dropdown writes `TileIndexDataDictionary[selectedTileIndex]` and rebuilds the tile-data grid (`Editor/Form1.cs:1803-1839`; `Engine/Gameplay/Map.cs:280-325`).

The React bridge drops that per-tile information:

- `TilePickerDto` carries only one `SelectedTileIndex`/`SelectedRowId` and the custom `Values` map, not tile index → row id (`Editor.Backend/Maps/MapToolDto.cs:37-55`).
- `MapCommands.Picker` projects row lists and `TileProperties` but not `TileIndexDataDictionary` (`Editor.Backend/Maps/MapCommands.cs:358-387`).
- A tile click calls `bindTile(index, selectedRowId)` and therefore writes the *previous* row onto the clicked tile (`Engine.Frontend/frontend/src/components/TilemapTool.jsx:123-131`, `:254-268`). The dropdown value is that stale global `selectedRowId` (`:234-247`), so there is nothing to switch to when the tile changes.

### 2. Tool panels clip instead of scrolling

- The webview root is height-bounded and hidden (`Engine.Frontend/frontend/src/styles.css:5-12`).
- `ToolHost` puts every body in `<main class="tool-content">` inside a full-height `.tool-window` grid (`Engine.Frontend/frontend/src/components/ToolHost.jsx:89-118`; `styles.css:1249-1256`).
- `.tool-content` only sets `min-height:0`; its child panel is not height-bound (`styles.css:1271-1273`). Only `.hierarchy-tool` declares `height:100%` (`styles.css:266-268`).
- Inspector, database, tilemap, and assets roots use `min-height:0`/`overflow:hidden` without `height:100%` (`styles.css:1433-1440`, `:1694-1702`, `:1915-1922`, `:2185-2193`), so their inner `overflow:auto` regions (`:1506-1517`, `:1823-1831`, `:1981-1992`, `:2329-2336`) have no definite height to scroll within. The panel's bottom inset disappears when the panel stops short of the window frame.

### 3. Hierarchy has no sibling order

- `SceneEntityDto.Order` is a flat traversal counter; roots are alphabetized and `Order` is assigned at emit time (`Editor.Backend/Scenes/SceneHierarchyDtos.cs:3-18`; `Editor.Backend/Scenes/EditorSceneSession.cs:180-186`, `:209-236`). `SceneHierarchySessionTests` pins that behavior (`Editor.Backend.Tests/SceneHierarchySessionTests.cs:145-178`).
- React sorts siblings by `order`, then name, then id (`Engine.Frontend/frontend/src/components/HierarchyTool.jsx:40-53`, `:71-80`).
- Drag/drop only reparents: dropping on a row calls `entity.reparent`, and dropping on blank tree area unparents (`HierarchyTool.jsx:478-514`).
- The engine stores entities in a dictionary and children in an insertion-ordered list with no authored sibling index (`Engine/ECS/Managers/EntityManager.cs:14`, `:209-212`; `Engine/ECS/GameObject.cs:68-69`, `:170-191`), and scene serialization has no order field (`Engine/Serialization/SceneSerializer.cs:41-61`). Persisting order in the scene would require engine/DTO changes, so this design keeps it in editor settings.

## Proposed design

### A. Tilemap: read the map, select without writing, bind/clear explicitly

**Backend (editor DTO + commands only):**

1. Add `IReadOnlyDictionary<int, string> TypeBindings` to `TilePickerDto` (`Editor.Backend/Maps/MapToolDto.cs:37-55`). It maps tilesheet index → canonical row id, derived solely from `map.TileIndexDataDictionary` and the rows already projected from `map.TileDatabase`. Rows that cannot be matched by `AssetID` (or display-name fallback, matching WinForms) are omitted, so the dropdown never offers an invalid id. No `Map`, grid, or `DataComponent` instance crosses the boundary.

2. Add one non-mutating command `map.tile.select` with required `tileIndex`. Its service method validates the index, sets `_selectedTileIndex`, sets `_selectedRowId` from `TypeBindings` (or `null` when unbound), and returns `Picker(map)`. Metadata: `map:write` permission, `MutatesScene=false`, no emitted events. This is the backend equivalent of `TilesetPictureBox_MouseClick` and the change-suppression flags in `Editor/Form1.cs:2024-2084`.

3. Extend `map.tile.type.set` so a blank `rowId` clears that tile's binding instead of being rejected. The command id and input schema stay the same; the service removes the `TileIndexDataDictionary` entry and rebuilds the grid, mirroring the WinForms `(None)` branch at `Editor/Form1.cs:1827-1838`. This avoids a second command for unassigning a type.

4. Keep `map.tile.type.set`, `map.tile.custom-value.set`, `map.paint.mode.set`, `map.tile.paint`, and `map.tile.value.set` semantics unchanged except that the type command now accepts blank for clearing. Command count becomes nine (from the eight registered at `Editor.Backend/Maps/MapCommands.cs:34-116`); add `map.tile.select` to `Engine.Frontend/tools/builtins/tilemap/tool.json:8-20` and its README.

**Frontend:**

- Tile-cell click calls `map.tile.select` and applies the returned picker (`Engine.Frontend/frontend/src/components/TilemapTool.jsx:254-268`).
- `readPicker` sets `selectedTileIndex`, `selectedRowId`, and `paintMode` from the DTO, and initializes the tile-value input from `picker.values[selectedTileIndex]` when present, otherwise the tile index (matching `GetCustomValueForTile`, which is what painting writes). This removes the stale local value at `:133-145`, `:173-175`, and `:276-288`.
- The `Tile Type` dropdown remains bound to `selectedRowId`; changing it calls `map.tile.type.set` for the currently selected tile, including the blank option to clear (`TilemapTool.jsx:234-247`).
- Add source-contract coverage in `Engine.Frontend.Tests/TilemapBundleTests.cs` so the generated bundle proves: cell click calls `map.tile.select`, no cell click calls `map.tile.type.set`, the dropdown reads the selected row, and the value input is initialized from the picker map.

### B. Scrolling: bind tool panels to the window and restore the bottom inset

Add one shared height rule and explicit bottom padding to the existing scroll regions; no JSX or native changes.

- In `Engine.Frontend/frontend/src/styles.css`, make `.tool-content > .panel` fill its grid row with `height:100%`, `min-height:0`, and `overflow:hidden`. This preserves the existing `.tool-window` grid (`styles.css:1249-1256`) and makes the panel's border/padding visible on all four edges.
- Keep each tool root's layout mode but ensure its scroll region is the flex/grid child that consumes the remaining height: `.inspector-cards` (`:1506-1517`), `.database-tool .database-grid` (`:1823-1831`), `.tilemap-tool .tilesheet-preview` (`:1981-1992`), and `.assets-browser-tool .asset-tree` (`:2329-2336`). Add `padding-bottom`/`scroll-padding-bottom` of one small spacing unit to those regions so the last item does not sit flush on the bottom border, and keep `overflow-x:hidden` where horizontal scroll would be noise.
- Add generated-bundle contract tests beside `ResizeCssTests.cs:10-72` asserting the `.tool-content>.panel` height rule and a bottom-inset declaration on the three reported tool scroll regions. Rebuild `Engine.Frontend/wwwroot/index.html` with `npm.cmd run build`; tests read the generated bundle (`ResizeCssTests.cs:74-75`), so source-only edits are not sufficient.

### C. Hierarchy: editor-settings order with drop-between-rows

**Editor settings and service:**

1. Add `Dictionary<string, List<string>> HierarchyOrderByScene` to `UserSettingsDto` (`Editor.Backend/Settings/UserSettingsDto.cs:3-29`), keyed by the scene path normalizer already used for icons (`EntityIconSyntax.NormalizeSceneKey`, `Editor.Backend/Settings/EntityIconDto.cs:55-71`). Keep `SchemaVersion` at 2: the property is additive, defaults to empty, and normalization drops invalid/duplicate ids.
2. Add `HierarchyOrderService` in `Editor.Backend/Settings`, following `EntityIconService`'s settings-only pattern (`Editor.Backend/Settings/EntityIconService.cs:10`, `:138-215`). It loads settings, canonicalizes GUID ids (preserving non-GUID keys as the icon commands do at `Editor.Backend/Settings/EntityIconCommands.cs:90-99`), and returns a full ordered id list for a scene. Missing ids are appended in the current hierarchy order so newly added entities remain visible.
3. Make `EditorSceneSession.GetHierarchy` use that order when assigning `SceneEntityDto.Order` (`Editor.Backend/Scenes/EditorSceneSession.cs:167-237`). The DTO shape is unchanged; React's existing `compareEntities` (`HierarchyTool.jsx:40-53`) then reflects the saved order. With no saved order, today's root name/id sort and child insertion order remain exactly as-is.

**Command and UI:**

- Add `entity.reorder` with required `id`, `targetId`, and `position` (`before` or `after`). It validates that both GUIDs exist in the active scene and share the same parent, then moves `id` relative to `targetId` in the settings list. It never calls `SetParent`, never marks the scene dirty, and returns `SceneHierarchyDto` from `GetHierarchy()` so React can apply the result directly.
- Metadata: `MutatesScene=false`, `Undoable=false`, emits `SceneHierarchyChanged` (the event the hierarchy already subscribes to at `HierarchyTool.jsx:4-8`), `scene:write` permission. Add `entity.reorder` to `OWN_EVENT_SOURCES` (`HierarchyTool.jsx:21-30`) so the command's own event does not re-arm a fetch loop. Add the id to `Engine.Frontend/tools/builtins/hierarchy/tool.json:8` and `README.md:21-26`; total catalog ids become 59 (57 before this work plus `map.tile.select` and `entity.reorder`, as counted in `Engine.Frontend.Tests/EditorBackendHostTests.cs:45-108`).
- In `renderNode`, keep the row button's drop handler for reparenting, and add a drop zone on `.tree-row-shell` that computes before/after from the pointer's position relative to the row midpoint. Show a thin insertion line while dragging. The self/descendant guard at `HierarchyTool.jsx:478-482` still applies.

**Tests:**

- Backend: settings normalization for the new map; reorder before/after within siblings; rejection across parents, unknown ids, and invalid `position`; `GetHierarchy` order with and without saved settings; command metadata and exact command-count updates in `Editor.Backend.Tests/SceneAndHierarchyCommandsTests.cs:67-95` and `EntityCommandsTests.cs:246-278`.
- Frontend: extend `Engine.Frontend.Tests/HierarchyEditBundleTests.cs:25-31`, `:81-93`, `:156-192`, `:225-235` for the reorder command id, drop-hint CSS, and the absence of reparent-on-between-row-drop. Manifest parity is covered by `BuiltInToolManifestTests.cs:98-118`.
- Rebuild the generated bundle and keep `HierarchyManifestPermissionsMatchItsDeclaredCommands` green with the new command's permission.

## Verification plan

1. TDD per issue: write failing tests, observe RED, implement minimally, observe GREEN.
2. `npm.cmd run build` after each frontend change; never hand-edit `Engine.Frontend/wwwroot/index.html`.
3. Full `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`; diff check with `git -c core.safecrlf=false diff --check`; Markdown link check on changed docs.
4. Run the Impeccable changed-code detector after the CSS/JS work and distinguish any pre-existing findings.
5. Browser-load the tilemap, assets, and inspector tool windows to confirm scrolling and bottom inset visually; if the Photino bridge is unavailable, record that and rely on C# source-contract tests as in the previous track.
6. Sync affected docs with exact `path:line` citations and honest status badges.

## Risks

- Tile row resolution by display name is a fallback for legacy map data; canonical `AssetID` remains authoritative.
- Editor-settings order is per project/scene path and will not travel with a scene file shared by another machine; this is the accepted trade-off for keeping scene DTOs unchanged.
- Adding two command ids changes pinned counts in existing tests and docs; all such claims must be updated in the same pass.
