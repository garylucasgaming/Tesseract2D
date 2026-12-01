# React Tool UX Track 2 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the React tilemap tool match WinForms tile semantics: tile type and custom value are per tileset tile index, grid cells store values, and painting is an explicit mode.

**Architecture:** Add narrow backend commands for tile-type binding, per-tile custom value, and paint mode; keep `map.tile.size` and `map.tile.value.set` single-purpose. Update the React picker to use those commands, overlay the selected tile's custom value, label grid coordinates as column/row, and gate native viewport paint intents on the backend paint-mode event. No `Engine.Core` behavior changes.

**Tech Stack:** React 19, Vite 8, xUnit, Photino, Editor.Backend DTO commands/events, PowerShell build script.

**Spec:** `docs/superpowers/specs/2026-11-28-react-tool-ux-design.md`

## Global Constraints

- Alpha v1, DesktopGL, 2D only.
- Do not modify `Engine/`, WinForms, `GISM/`, `MockGame`, `.mgcb`, `BuildContent.targets`, or content output paths.
- Do not commit, stage, push, pull, merge, reset, clean, or open a PR.
- Frontend source changes require `npm.cmd run build`; never hand-edit `Engine.Frontend/wwwroot/index.html`.
- Full verification: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1` and `git -c core.safecrlf=false diff --check`.
- TDD: failing source-contract/backend test → observed RED → minimal implementation → observed GREEN.
- Text UI tests are C# source-contract tests because no JS DOM runner exists; live UIA is used only where it can actually drive the control.
- A12 remains open; this is tool UX evidence only.
- Icons are authored SVG, not Unicode glyphs or emoji; custom icon persistence remains Track 3.
- Live engine-scene rendering remains Track 4; paint-mode gating is input policy only.

## Review Focus

- A tile type binding must not change `tileSize`, `scale`, or a grid cell: `MapTileTypeSetBindsSelectedTileWithoutChangingSizeOrCell`.
- A per-tile custom value must write `TileProperties[tileIndex]`, not `Grid[x,y]`: `MapTileCustomValueSetWritesTilePropertyNotGridCell`.
- `map.tile.size` must no longer be a backdoor for binding/value writes: `MapTileSizeNoLongerAcceptsBindingFields`.
- The preview must show the selected tile's custom value, not the raw cell index on every tile: `TilemapPreviewOverlayShowsSelectedTileCustomValue`.
- Paint mode must be an explicit toggle that gates native viewport clicks: `NativeViewportPaintIgnoresClicksWhenPaintModeDisabled` and `PaintRouterIgnoresClicksUntilModeEnabled`.
- A malformed paint-mode event payload must never enable painting or break input: `PaintRouterIgnoresMalformedModePayload`.

---

### Task 1: Clean backend tile selection/value commands

**Files:**
- Modify: `Editor.Backend/Events/EditorEventTypes.cs`
- Modify: `Editor.Backend/Maps/MapCommands.cs`
- Modify: `Editor.Backend/Maps/MapToolDto.cs`
- Modify: `Editor.Backend.Tests/MapCommandsTests.cs`
- Modify: `Engine.Frontend.Tests/EditorBackendHostTests.cs`
- Modify: `Engine.Frontend/tools/builtins/tilemap/tool.json`

**Interfaces:**
- Consumes: existing `EditorSceneSession.RequireActiveScene()`, `Map.TileProperties`, `Map.TileIndexDataDictionary`, `Map.RebuildTileDataGrid()`, `Map.GetCustomValueForTile`, and `CommandDispatcher` metadata publishing.
- Produces: `map.tile.type.set { tileIndex, rowId }`, `map.tile.custom-value.set { tileIndex, value }`, and `map.paint.mode.set { enabled }`; `TilePickerDto` gains `bool PaintMode`; `EditorEventTypes.MapPaintModeChanged`.

- [ ] **Step 1: Write failing backend tests**

In `Editor.Backend.Tests/MapCommandsTests.cs`, add the three focused tests named in Review Focus, add the new ids to `MapCommandIds`, and extend the metadata assertions to require `MapPaintModeChanged` on `map.paint.mode.set`, `MutatesScene == false` for mode, and `MutatesScene == true` for the two tile writes. Update existing fixture setup calls that currently pass `rowId`/`tileIndex`/`value` to `map.tile.size` so they use `map.tile.type.set` or `map.tile.custom-value.set`. In `Engine.Frontend.Tests/EditorBackendHostTests.cs`, add the three ids to `expected`.

Assertions for the new tests:
- `MapTileTypeSetBindsSelectedTileWithoutChangingSizeOrCell`: after `map.tile.type.set { tileIndex = 3, rowId = FirstRowId }`, picker `selectedTileIndex == 3`, `selectedRowId == FirstRowId`, `tileSize` unchanged, `values` unchanged, and grid cell `(0,0)` remains `0`; a `MapTileChanged` and `DirtyStateChanged` are published.
- `MapTileCustomValueSetWritesTilePropertyNotGridCell`: after `map.tile.custom-value.set { tileIndex = 3, value = 17 }`, `picker.values[3] == 17` and grid cell `(0,0)` remains `0`.
- `MapPaintModeSetIsNonMutatingAndEmitsModeEvent`: after `map.paint.mode.set { enabled = true }`, `picker.paintMode == true`, no `DirtyStateChanged`, and an event of type `EditorEventTypes.MapPaintModeChanged` carries `paintMode == true`.
- `MapTileSizeNoLongerAcceptsBindingFields`: `map.tile.size` with extra `rowId`/`tileIndex`/`value` succeeds but leaves `selectedTileIndex == null`, `selectedRowId == null`, and `values` unchanged.

- [ ] **Step 2: Run tests to verify RED**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter FullyQualifiedName~MapCommandsTests`
Expected: FAIL because the new commands/event/DTO field do not exist. Also run `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~EditorBackendHostTests` and observe FAIL on the missing registered ids.

- [ ] **Step 3: Implement the minimal backend change**

In `EditorEventTypes.cs`, add `public const string MapPaintModeChanged = "MapPaintModeChanged";`.

In `MapToolDto.cs`, append `bool PaintMode` to `TilePickerDto`.

In `MapCommands.cs`:
- Register `map.tile.type.set` and `map.tile.custom-value.set` as write commands with `map:write`, `MutatesScene: true`, and `MapTileChanged`; register `map.paint.mode.set` with `map:write`, `MutatesScene: false`, and `MapPaintModeChanged`.
- Remove `TileIndex`, `RowId`, and `Value` from `TileSizeRequest`; `SetTileSize` validates and applies only `tileSize`/`scale`.
- Add `BindTile(int tileIndex, string rowId)` that validates the index and row, sets `TileIndexDataDictionary[tileIndex]`, calls `RebuildTileDataGrid()`, stores `_selectedTileIndex`/`_selectedRowId`, and returns `Picker(map)`.
- Add `SetCustomValue(int tileIndex, int value)` that validates index and the existing `MinTileValue`/`MaxTileValue` range, writes `TileProperties[tileIndex]`, stores `_selectedTileIndex`, and returns `Picker(map)`.
- Add `SetPaintMode(bool enabled)` that stores `_paintMode` and returns `Picker(map)`.
- Include `_paintMode` in every `Picker(map)` result.

In `tool.json`, add the three command ids and `MapPaintModeChanged` to `events`. Do not change `map.list`, `map.select`, `map.tile.paint`, or `map.tile.value.set`.

- [ ] **Step 4: Run tests to verify GREEN**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter FullyQualifiedName~MapCommandsTests`
Expected: PASS.

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter "FullyQualifiedName~EditorBackendHostTests|FullyQualifiedName~BuiltInToolManifestTests"`
Expected: PASS.

- [ ] **Step 5: Record in the ledger**

Run the plan's `task-done` script for Task 1 with the two GREEN test commands. Do not commit; the standing constraint forbids it.

---

### Task 2: React tilemap semantics and shipped bundle

**Files:**
- Modify: `Engine.Frontend/frontend/src/components/TilemapTool.jsx`
- Modify: `Engine.Frontend/frontend/src/styles.css`
- Modify: `Engine.Frontend.Tests/TilemapBundleTests.cs`
- Rebuild: `Engine.Frontend/wwwroot/index.html` via `npm.cmd run build` only

**Interfaces:**
- Consumes: `TilePickerDto.values`, `TilePickerDto.selectedTileIndex`, `TilePickerDto.paintMode`, and the three commands from Task 1.
- Produces: React helpers `bindTile`, `commitTileValue`, `togglePaintMode`, and `paintCell` with source-contract anchor names; generated bundle containing the new labels, overlay, and toggle.

- [ ] **Step 1: Write failing source-contract tests**

In `Engine.Frontend.Tests/TilemapBundleTests.cs`:
- Replace `Tile database row` with `Tile Type` and `Cell X`/`Cell Y` with `Grid Column`/`Grid Row` in `AccessibleLabels`.
- Add `TilemapSourceUsesTileTypeAndColumnRowLabels`: source contains `<span>Tile Type</span>`, `aria-label="Tile Type"`, `<span>Grid Column</span>`, `<span>Grid Row</span`; source does not contain `Tile database row`, `<span>Cell X`, or `<span>Cell Y`.
- Add `TilemapSourceUsesCleanTileCommands`: `bindTile` body sends `map.tile.type.set` and does not contain `map.tile.size`; `commitTileValue` body sends `map.tile.custom-value.set` and does not contain `map.tile.value.set`; `togglePaintMode` sends `map.paint.mode.set`; `paintCell` still sends `map.tile.paint`.
- Add `TilemapPreviewOverlayShowsSelectedTileCustomValue`: source defines `selectedValue` from `picker?.values`, renders a `tile-value-overlay` only when a tile is selected, and does not render the raw `{index}` text in each tile button.
- Add `TilemapSourceHasRealPaintModeToggle`: source holds `paintMode`, renders `aria-pressed`, shows `Enable paint mode` and `Disable paint mode`, and no longer contains the one-shot label `Paint selected tile`.
- Add `ShippedBundleKeepsTilemapSemantics`: generated bundle contains `Tile Type`, `Grid Column`, `Grid Row`, `tile-value-overlay`, and `map.paint.mode.set`, and does not contain `Tile database row` or `Cell X`.

- [ ] **Step 2: Run tests to verify RED**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~TilemapBundleTests`
Expected: FAIL on the new label/command/overlay/toggle assertions.

- [ ] **Step 3: Implement the React and CSS change**

In `TilemapTool.jsx`:
- Rename the select label/aria-label to `Tile Type`; rename paint fields to `Grid Column` and `Grid Row` with matching aria-labels.
- Make `bindTile(tileIndex, rowId)` call only `map.tile.type.set { tileIndex, rowId }` and update local selection from the returned picker.
- Make `commitTileValue()` call `map.tile.custom-value.set { tileIndex, value }` using `selectedTileIndex`; do not send coordinates.
- Make `togglePaintMode()` call `map.paint.mode.set { enabled: !paintMode }` and store `paintMode` from the returned picker.
- Keep `paintCell()` as the explicit `map.tile.paint { x, y }` command using the grid column/row fields.
- Add `paintMode` to `SELF_SOURCES`; keep `map.list` and `map.select` as the only picker reads.
- Replace per-cell `{index}` text with a `tile-value-overlay` span on the selected tile showing `selectedValue`; keep the data URL tilesheet background.
- Replace the one-shot paint button with a toggle button using `aria-pressed={paintMode}` and the two exact labels.

In `styles.css`, add scoped `.tilemap-tool .tile-value-overlay` and `.tilemap-tool .paint-mode-toggle[aria-pressed="true"]` rules; keep the existing data URL restriction and scoped selector set.

Run `npm.cmd run build` from `Engine.Frontend/frontend` to regenerate `wwwroot/index.html`. Do not hand-edit the generated file.

- [ ] **Step 4: Run tests to verify GREEN**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~TilemapBundleTests`
Expected: PASS.

- [ ] **Step 5: Record in the ledger**

Run the plan's `task-done` script for Task 2 with the GREEN Tilemap test command. Do not commit.

---

### Task 3: Gate native viewport paint on paint mode

**Files:**
- Modify: `Engine.Frontend/Viewport/ViewportTilePaintController.cs`
- Modify: `Engine.Frontend/Viewport/ViewportTilePaintRouter.cs`
- Modify: `Engine.Frontend.Tests/TilemapBundleTests.cs`
- Create: `Engine.Frontend.Tests/ViewportTilePaintRouterTests.cs`

**Interfaces:**
- Consumes: `EditorEventTypes.MapPaintModeChanged` from Task 1 and `TilePickerDto.paintMode`.
- Produces: `ViewportTilePaintController.SetPaintMode(bool)` and `Enabled`; router starts disabled and follows both `MapTileChanged` and `MapPaintModeChanged` payloads.

- [ ] **Step 1: Write failing tests**

In `Engine.Frontend.Tests/TilemapBundleTests.cs`, update the two existing controller tests to call `SetPaintMode(true)` before `TryPaint`, and add `NativeViewportPaintIgnoresClicksWhenPaintModeDisabled`: a fresh controller sends nothing and `TryPaint` returns `false`.

Create `ViewportTilePaintRouterTests.cs` with:
- `PaintRouterIgnoresClicksUntilModeEnabled`: router starts disabled; publish `EditorEventTypes.MapPaintModeChanged` with `{ paintMode = true }`; a click then dispatches `map.tile.paint` with the computed cell.
- `PaintRouterDisablesWhenModeTurnsOff`: after enabling, publish `{ paintMode = false }`; a click sends nothing.
- `PaintRouterIgnoresMalformedModePayload`: publish a non-object payload and an object with a string `paintMode`; the router stays disabled and no exception escapes.

- [ ] **Step 2: Run tests to verify RED**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter "FullyQualifiedName~TilemapBundleTests|FullyQualifiedName~ViewportTilePaintRouterTests"`
Expected: FAIL because `SetPaintMode`/`Enabled` and the router's mode subscription do not exist.

- [ ] **Step 3: Implement the minimal gating change**

In `ViewportTilePaintController.cs`, add `public bool Enabled { get; private set; }`, add `public void SetPaintMode(bool enabled) => Enabled = enabled;`, and make `TryPaint` return `false` before coordinate math when disabled. Keep the command id and cell math unchanged.

In `ViewportTilePaintRouter.cs`, start the controller disabled, subscribe to `MapPaintModeChanged`, parse a boolean `paintMode` from either `MapPaintModeChanged` or `MapTileChanged` payloads, and call `SetPaintMode`. Ignore malformed payloads without throwing.

- [ ] **Step 4: Run tests to verify GREEN**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter "FullyQualifiedName~TilemapBundleTests|FullyQualifiedName~ViewportTilePaintRouterTests"`
Expected: PASS.

- [ ] **Step 5: Record in the ledger**

Run the plan's `task-done` script for Task 3 with the GREEN test command. Do not commit.

---

### Task 4: Full verification and docs sync

**Files:**
- Modify: `docs/14-alpha-todo.md`
- Modify: `docs/08-react-editor-boundary.md`
- Modify: `Engine.Frontend/README.md`
- Modify: `.superpowers/sdd/2026-11-28-react-tool-ux-track2/progress.md`

**Interfaces:**
- Consumes: all task results.
- Produces: honest status, exact counts, and source-linked evidence.

- [ ] **Step 1: Run full build**

Run: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`
Expected: all eight projects build; Engine.Tests, Engine.Frontend.Tests, and Editor.Backend.Tests pass. Record exact counts.

- [ ] **Step 2: Run diff check**

Run: `git -c core.safecrlf=false diff --check`
Expected: no output and exit code 0.

- [ ] **Step 3: Run Impeccable detector**

Run: `D:\GameDevelopment\Tesseract2D\.opencode\skills\impeccable\scripts\impeccable.cmd detect --json --changed`
Expected: no new Blocker/High/Medium findings from this track. Log any pre-existing theme findings for later.

- [ ] **Step 4: Update docs and ledger**

In `docs/14-alpha-todo.md`, update A8 with the three new commands, the paint-mode gate, and the exact test names; update A12 with the new full-build counts and the caveat that A12, icon persistence, and live engine-scene rendering remain open. In `docs/08-react-editor-boundary.md`, update the registered command count from 52 to 55, add `MapPaintModeChanged`, and describe paint mode as a DTO/event gate with no engine coupling. In `Engine.Frontend/README.md`, note the clean tilemap command split and that the generated bundle was rebuilt by `npm.cmd run build`.

Record in the ledger with `task-done`. Do not commit.
