# React Tool UX Follow-ups Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make tilemap selection follow stored tile types, make the tilemap/assets/inspector panels scroll within the tool window with a visible bottom edge, and add editor-settings sibling reordering to the Hierarchy.

**Architecture:** Tilemap reads the active scene's `Map` through new/extended editor DTO commands; React applies the returned picker instead of writing on tile click. Tool panels get a shared bounded-height CSS rule so existing `overflow:auto` regions work. Hierarchy order is a normalized editor-settings list applied to the existing `SceneEntityDto.Order`; a settings-only `entity.reorder` command and between-row drop hint drive it without touching scene data.

**Tech Stack:** .NET 8, C#, xUnit, React/Vite, Photino host, YamlDotNet-backed editor user settings.

**Spec:** [docs/superpowers/specs/2026-11-28-react-tool-ux-followups-design.md](../specs/2026-11-28-react-tool-ux-followups-design.md)

## Global Constraints

- DesktopGL, Alpha v1, 2D only. A12 remains open; the native viewport still draws placeholders.
- No commits, staging, pushes, pulls, resets, cleans, merges, PRs, or worktrees. Base/HEAD stays `6ba8da0702bb4733784483ae5142592486ac34be`; staged count stays `0`.
- TDD is mandatory: write a failing test, observe RED, implement minimally, observe GREEN. Record each task in `.superpowers/sdd/2026-11-28-react-tool-ux-followups/progress.md` without committing.
- Rebuild the frontend only with `npm.cmd run build`. Never hand-edit `Engine.Frontend/wwwroot/index.html`.
- Do not add `Engine.Core` behavior, engine→editor coupling, scene/entity DTO fields, or manifest schema changes.
- Do not touch `GISM/`, `MockGame`, `.mgcb`, `BuildContent.targets`, content output paths, or WinForms.
- Full verification: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1` and `git -c core.safecrlf=false diff --check`; validate Markdown links.
- Command ids may be added to manifests, but every count, README, and permission-parity test must be updated in the same task.

## Review Focus

- **A stored tile binding with an uppercase or display-name-only row id** must resolve to a valid canonical row in the picker and never produce an invalid dropdown value — pinned by `MapPickerProjectsTileTypeBindings` (Task 1).
- **Selecting an unbound tile** must show a blank Tile Type, the tile-index custom value, and no scene write — pinned by `MapTileSelectOnUnboundTileReturnsBlankRowAndIndexValue` (Task 1) and the cell-click source contract (Task 2).
- **A tool window shorter than its content** must scroll internally and keep the bottom panel inset visible — pinned by `GeneratedBundleBindsToolPanelsToWindowHeight` and `GeneratedBundlePadsToolScrollRegionsAtBottom` (Task 3).
- **Reordering across parents, to self, or with a stale id** must be rejected without writing settings — pinned by `EntityReorderRejectsCrossParentAndSelf` and `EntityReorderRejectsUnknownIdAndInvalidPosition` (Task 5).
- **Uppercase GUIDs and stale saved order entries** must canonicalize/prune rather than create unreachable keys — pinned by `HierarchyOrderServiceAppendsMissingIdsAndPrunesStale` (Task 4).

---

### Task 1: Tilemap backend reads the map and selects without writing

**Files:**
- Modify: `Editor.Backend/Maps/MapToolDto.cs:31-55`
- Modify: `Editor.Backend/Maps/MapCommands.cs:34-116`, `:209-387`, `:427-440`
- Modify: `Engine.Frontend/tools/builtins/tilemap/tool.json:8-20`
- Modify: `Engine.Frontend/tools/builtins/tilemap/README.md`
- Test: `Editor.Backend.Tests/MapCommandsTests.cs:41-51`, `:331-356`, `:419-450`
- Ledger: `.superpowers/sdd/2026-11-28-react-tool-ux-followups/progress.md`

**Interfaces:**
- Consumes: `GameScene.ActiveMap` (`Engine/ECS/GameScene.cs:40-48`), `Map.TileIndexDataDictionary` (`Engine/Gameplay/Map.cs:183-193`), `Map.TileProperties` (`Engine/Gameplay/Map.cs:106-112`), existing `MapFixture`/`Dispatch` helpers (`Editor.Backend.Tests/MapCommandsTests.cs:452-474`).
- Produces: `TilePickerDto.TypeBindings` (`IReadOnlyDictionary<int,string>`), `map.tile.select` with required `tileIndex`, and `map.tile.type.set` accepting blank `rowId` as a clear. `MapToolService.BindTile(int tileIndex, string? rowId)` handles both bind and clear.

- [x] **Step 1: Write the failing tests**

In `Editor.Backend.Tests/MapCommandsTests.cs` add:

```csharp
[Fact]
public async Task MapPickerProjectsTileTypeBindings()
{
    // Bind tile 3 with FirstRowId.ToUpperInvariant(), then dispatch map.list.
    // Assert picker.GetProperty("typeBindings").GetProperty("3").GetString()
    // equals FirstRowId, and that an unmatched binding is omitted.
}

[Fact]
public async Task MapTileSelectLoadsStoredTypeAndValueWithoutWriting()
{
    // Bind tile 3 to SecondRowId, set custom value 17 on tile 3, then dispatch
    // map.tile.select { tileIndex = 3 }. Assert selectedTileIndex=3,
    // selectedRowId=SecondRowId, values["3"]=17, map grid unchanged, and
    // no DirtyStateChanged event.
}

[Fact]
public async Task MapTileSelectOnUnboundTileReturnsBlankRowAndIndexValue()
{
    // Dispatch map.tile.select { tileIndex = 3 } with no binding.
    // Assert selectedRowId is JSON null and map.TileIndexDataDictionary has no key 3.
}

[Fact]
public async Task MapTileTypeSetWithBlankRowIdClearsBinding()
{
    // Bind tile 3, then dispatch map.tile.type.set { tileIndex=3, rowId="" }.
    // Assert selectedRowId is JSON null, dictionary no longer has key 3, and
    // map.TileDataGrid for the affected cells is rebuilt to null.
}
```

Update `MapCommandIds` at `:41-51` to include `"map.tile.select"`, and rename/extend `MapCommandsDeclareExactlyEightCommandsAndEvents` at `:419-450` to assert nine commands, `map.tile.select` has `MutatesScene=false`, no emitted events, `map:write` permission, and the other metadata assertions remain unchanged.

- [x] **Step 2: Run tests to verify they fail**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter FullyQualifiedName~MapCommandsTests`
Expected: FAIL because `typeBindings` is absent, `map.tile.select` is not registered, and blank `rowId` is rejected.

- [x] **Step 3: Implement the backend changes**

- Add `TypeBindings` to `TilePickerDto` and populate it in `MapCommands.Picker` by resolving each `TileIndexDataDictionary` value against the already-projected rows: prefer `AssetID` equality (`Guid`, ordinal), fall back to case-insensitive `DisplayName`; omit unmatched entries.
- Add `SelectTile(int tileIndex)` to `MapToolService`: validate `tileIndex >= 0`, set `_selectedTileIndex`, look up `TypeBindings` for `_selectedRowId`, return `Picker(map)`. It must not call `RebuildTileDataGrid` or mutate `Map`.
- Change `BindTile(int tileIndex, string? rowId)` so null/blank removes the dictionary entry and rebuilds; keep the nonblank `RequireRow` path unchanged.
- Register `map.tile.select` via the existing `RegisterWrite` helper with `mutatesScene:false` and no emitted events. Keep `map.tile.type.set`'s required schema `["tileIndex","rowId"]` but read `rowId` with a helper that permits an empty string.
- Add the command id to `tool.json:8-20` and its README command list.

- [x] **Step 4: Run tests to verify they pass**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter FullyQualifiedName~MapCommandsTests`
Expected: PASS, including the renamed nine-command metadata test.

- [x] **Step 5: Record Task 1 in the ledger without committing**

Append one line to `.superpowers/sdd/2026-11-28-react-tool-ux-followups/progress.md` with the RED error, GREEN result, and source paths. Do not stage or commit.

---

### Task 2: Tilemap React picker applies the returned tile state

**Files:**
- Modify: `Engine.Frontend/frontend/src/components/TilemapTool.jsx:38-57`, `:123-145`, `:234-288`
- Test: `Engine.Frontend.Tests/TilemapBundleTests.cs`
- Build output: `Engine.Frontend/wwwroot/index.html` (generated only)

**Interfaces:**
- Consumes: `TilePickerDto.TypeBindings`, `map.tile.select`, and blank-`rowId` clearing from Task 1.
- Produces: a tile click that selects without binding; a dropdown bound to `selectedRowId`; a tile-value input initialized from the selected picker value.

- [x] **Step 1: Write the failing source-contract tests**

Add to `Engine.Frontend.Tests/TilemapBundleTests.cs`:

```csharp
[Fact]
public void TilemapCellClickSelectsWithoutBinding()
{
    // Assert the bundle contains sendCommand("map.tile.select" with tileIndex
    // on a tilesheet cell click and does not contain a cell-click call to
    // sendCommand("map.tile.type.set".
}

[Fact]
public void TilemapDropdownUsesPickerSelectedRow()
{
    // Assert the Tile Type select value is selectedRowId and its change handler
    // still sends map.tile.type.set for the selected tile, including "".
}

[Fact]
public void TilemapValueInputUsesSelectedTileValue()
{
    // Assert the value state initializer reads picker.values[selectedTileIndex]
    // with a tileIndex fallback before commitTileValue sends map.tile.custom-value.set.
}
```

- [x] **Step 2: Run tests to verify they fail**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~TilemapBundleTests`
Expected: FAIL because the bundle still shows `bindTile(index, selectedRowId)` on cell click.

- [x] **Step 3: Implement the React changes**

- Add `selectTile(index)` that calls `map.tile.select` with `{ tileIndex: index }` through the existing `run` helper and applies `readPicker(dto)`.
- In `readPicker`, set `selectedTileIndex`, `selectedRowId`, `paintMode`, and `value` from the returned picker; use `picker.values[selectedTileIndex] ?? selectedTileIndex` for the value.
- Change the cell `onClick` to `selectTile(index)`; keep `bindTile` only for the dropdown handler and allow the blank option to send `rowId: ""`.
- Keep `selectedValue` overlay logic and paint flow unchanged.

- [x] **Step 4: Rebuild the frontend and run tests**

Run: `npm.cmd run build` in `Engine.Frontend/frontend`, then
`dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~TilemapBundleTests`
Expected: PASS and a regenerated `Engine.Frontend/wwwroot/index.html`.

- [x] **Step 5: Record Task 2 in the ledger without committing**

Append the RED/GREEN evidence and build result. Do not stage or commit.

---

### Task 3: Bound tool panel height and restore the bottom edge

**Files:**
- Modify: `Engine.Frontend/frontend/src/styles.css:39-51`, `:1249-1273`, `:1506-1517`, `:1823-1831`, `:1981-1992`, `:2329-2336`
- Test: `Engine.Frontend.Tests/ResizeCssTests.cs:10-99`
- Build output: `Engine.Frontend/wwwroot/index.html` (generated only)

**Interfaces:**
- Consumes: the existing `.tool-window`/`.tool-content` grid and the four named scroll regions.
- Produces: a generated-bundle CSS contract for bounded panels and bottom padding.

- [x] **Step 1: Write the failing generated-bundle tests**

Add to `Engine.Frontend.Tests/ResizeCssTests.cs`:

```csharp
[Fact]
public void GeneratedBundleBindsToolPanelsToWindowHeight()
{
    // RuleBody(css, @"\.tool-content>\.panel") must contain height:100%,
    // min-height:0, and overflow:hidden.
}

[Fact]
public void GeneratedBundlePadsToolScrollRegionsAtBottom()
{
    // Rule bodies for .inspector-cards, .database-tool .database-grid,
    // .tilemap-tool .tilesheet-preview, and .assets-browser-tool .asset-tree
    // must each contain padding-bottom or scroll-padding-bottom, and retain
    // vertical auto overflow.
}
```

- [x] **Step 2: Run tests to verify they fail**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~ResizeCssTests`
Expected: FAIL because no `.tool-content > .panel` height rule exists.

- [x] **Step 3: Implement the CSS**

- Add a shared `.tool-content > .panel { height:100%; min-height:0; overflow:hidden; }` rule near the tool-window rules; do not change `.tool-window`'s grid template.
- Add a small `padding-bottom` (and matching `scroll-padding-bottom`) to `.inspector-cards`, `.database-tool .database-grid`, `.tilemap-tool .tilesheet-preview`, and `.assets-browser-tool .asset-tree`, preserving their existing vertical `overflow:auto`.
- Do not add native `minHeight`/`minWidth` declarations or new media-query density rules.

- [x] **Step 4: Rebuild the frontend and run tests**

Run: `npm.cmd run build` in `Engine.Frontend/frontend`, then
`dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~ResizeCssTests`
Expected: PASS.

- [x] **Step 5: Record Task 3 in the ledger without committing**

Append RED/GREEN evidence, note that no JSX or native manifest changed, and do not stage or commit.

---

### Task 4: Editor-settings hierarchy order service

**Files:**
- Modify: `Editor.Backend/Settings/UserSettingsDto.cs:24-29`
- Modify: `Editor.Backend/Settings/UserSettingsService.cs:163-176`, `:271-315`
- Create: `Editor.Backend/Settings/HierarchyOrderService.cs`
- Modify: `Editor.Backend/Scenes/EditorSceneSession.cs:31-36`, `:167-237`
- Test: `Editor.Backend.Tests/UserSettingsTests.cs`, `Editor.Backend.Tests/SceneHierarchySessionTests.cs:145-178`
- Test: `Editor.Backend.Tests/HierarchyOrderServiceTests.cs` (new)
- Ledger: `.superpowers/sdd/2026-11-28-react-tool-ux-followups/progress.md`

**Interfaces:**
- Consumes: `EntityIconSyntax.NormalizeSceneKey` / `NormalizeEntityId` (`Editor.Backend/Settings/EntityIconDto.cs:55-82`) and `SceneHierarchyDto` (`Editor.Backend/Scenes/SceneHierarchyDtos.cs:12-18`).
- Produces: `UserSettingsDto.HierarchyOrderByScene` (`Dictionary<string, List<string>>`), `HierarchyOrderService.ApplyOrder(string scenePath, IReadOnlyList<string> currentIds)`, and `HierarchyOrderService.ReorderAsync(string scenePath, string id, string targetId, string position, SceneHierarchyDto current)`. `EditorSceneSession.GetHierarchy()` assigns `Order` from the ordered list while keeping the DTO shape unchanged.

- [x] **Step 1: Write the failing tests**

```csharp
[Fact]
public void UserSettingsNormalizeKeepsCanonicalHierarchyOrder()
{
    // Save settings with "\\Content\\Scenes\\Main.scene", an uppercase GUID id,
    // a duplicate, and a blank id. Assert the normalized scene key uses "/",
    // the GUID is lowercase D, and the blank/duplicate entries are gone.
}

[Fact]
public void HierarchyOrderServiceAppendsMissingIdsAndPrunesStale()
{
    // Given saved order [A, stale, B] and current ids [B, C, A], ApplyOrder
    // returns [A, B, C]; stale is pruned and C is appended in current order.
}

[Fact]
public void GetHierarchyUsesEditorOrderWhenPresent()
{
    // Save order with child B before sibling A under the same parent.
    // Assert GetHierarchy().Entities orders B before A and Order is 0/1.
}

[Fact]
public void GetHierarchyKeepsNameSortWithoutSavedOrder()
{
    // With an empty settings map, assert the existing root name/id sort
    // and flat traversal Order behavior from SceneHierarchySessionTests.
}
```

- [x] **Step 2: Run tests to verify they fail**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter "FullyQualifiedName~UserSettingsTests|FullyQualifiedName~SceneHierarchySessionTests|FullyQualifiedName~HierarchyOrderServiceTests"`
Expected: FAIL because `HierarchyOrderByScene` and `HierarchyOrderService` do not exist.

- [x] **Step 3: Implement settings and ordering**

- Add `HierarchyOrderByScene` to `UserSettingsDto` with `OrdinalIgnoreCase` scene keys; keep `SchemaVersion` at 2.
- Add `NormalizeHierarchyOrder` to `UserSettingsService.Normalize` using the existing scene/entity syntax helpers, GUID canonicalization (`Guid.TryParse` → `ToString("D")`), and duplicate removal.
- Create `HierarchyOrderService(UserSettingsService settings)` with `ApplyOrder` and `ReorderAsync`. `ApplyOrder` must filter saved ids to current ids and append missing current ids; it must not save. `ReorderAsync` validates exact `position` values `before`/`after`, canonicalizes both ids, requires distinct siblings, writes the new list, and returns `current` with each entity's `Order` replaced by its index.
- Give `EditorSceneSession` a private `HierarchyOrderService` built from its `_settings`; call `ApplyOrder` in `GetHierarchy` before emitting DTOs and replace `entities.Count` at `:227` with the rank from that list. Preserve the empty-settings branch exactly.

- [x] **Step 4: Run tests to verify they pass**

Run: the same filtered command from Step 2.
Expected: PASS, including the unchanged no-settings behavior.

- [x] **Step 5: Record Task 4 in the ledger without committing**

Append RED/GREEN evidence and note that no scene DTO or engine file changed. Do not stage or commit.

---

### Task 5: `entity.reorder` command and wiring

**Files:**
- Create: `Editor.Backend/Settings/HierarchyOrderCommands.cs`
- Modify: `Engine.Frontend/Host/EditorBackendHost.cs:60-90`
- Modify: `Engine.Frontend/tools/builtins/hierarchy/tool.json:7-9`
- Modify: `Engine.Frontend/tools/builtins/hierarchy/README.md:14-38`
- Test: `Editor.Backend.Tests/HierarchyOrderCommandsTests.cs` (new)
- Test: `Editor.Backend.Tests/SceneAndHierarchyCommandsTests.cs:67-95`, `Editor.Backend.Tests/EntityCommandsTests.cs:246-278`
- Test: `Engine.Frontend.Tests/EditorBackendHostTests.cs:45-107`, `Engine.Frontend.Tests/BuiltInToolManifestTests.cs:98-118`

**Interfaces:**
- Consumes: `HierarchyOrderService` from Task 4 and `EditorSceneSession.GetHierarchy()`.
- Produces: registered `entity.reorder` with required `id`, `targetId`, `position`; metadata `MutatesScene=false`, `Undoable=false`, `SceneHierarchyChanged`, `scene:write`; catalog ids become 59.

- [x] **Step 1: Write the failing tests**

```csharp
[Fact]
public async Task EntityReorderMovesSiblingBeforeTarget()
{
    // Start from current hierarchy DTO, dispatch id=A target=B position="before".
    // Assert returned DTO order has A immediately before B and settings persisted.
}

[Fact]
public async Task EntityReorderMovesSiblingAfterTarget()
{
    // Same with position="after"; assert A immediately after B.
}

[Fact]
public async Task EntityReorderRejectsCrossParentAndSelf()
{
    // Dispatch across parents and id==targetId. Assert failure and unchanged settings.
}

[Fact]
public async Task EntityReorderRejectsUnknownIdAndInvalidPosition()
{
    // Dispatch unknown id and position="middle". Assert failure and unchanged settings.
}

[Fact]
public async Task EntityReorderIsSettingsOnlyMetadata()
{
    // command.describe: MutatesScene=false, Undoable=false, emits
    // SceneHierarchyChanged, permissions contain scene:write; no DirtyStateChanged.
}
```

Update command-count expectations to 59 and add `entity.reorder` to the hierarchy manifest/README command lists.

- [x] **Step 2: Run tests to verify they fail**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter FullyQualifiedName~HierarchyOrderCommandsTests`
Expected: FAIL because the command is not registered.

- [x] **Step 3: Implement and register the command**

- Create `HierarchyOrderCommands.Register(CommandCatalog catalog, HierarchyOrderService order, EditorSceneSession session)` with its own `CreateMetadata` helper so `EntityCommands`' `MutatesScene:true` default is untouched.
- Handler: deserialize an `EntityReorderRequest { Id, TargetId, Position }`, then call `order.ReorderAsync(session.ActiveScenePath!, request.Id, request.TargetId, request.Position, session.GetHierarchy())` and serialize the returned `SceneHierarchyDto`.
- Register in `EditorBackendHost` after `EntityIconCommands.Register`; keep `RegisteredCommandIds` derived from the catalog so the count becomes 59 automatically.

- [x] **Step 4: Run tests to verify they pass**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter "FullyQualifiedName~HierarchyOrderCommandsTests|FullyQualifiedName~SceneAndHierarchyCommandsTests|FullyQualifiedName~EntityCommandsTests"` and
`dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter "FullyQualifiedName~EditorBackendHostTests|FullyQualifiedName~BuiltInToolManifestTests"`
Expected: PASS with 59 catalog ids and manifest parity intact.

- [x] **Step 5: Record Task 5 in the ledger without committing**

Append RED/GREEN evidence and command-count change. Do not stage or commit.

---

### Task 6: Hierarchy drop-between-rows UI

**Files:**
- Modify: `Engine.Frontend/frontend/src/components/HierarchyTool.jsx:4-30`, `:478-514`, `:516-579`
- Modify: `Engine.Frontend/frontend/src/styles.css` near hierarchy tree rules (`:222-228`, `:266-268`)
- Test: `Engine.Frontend.Tests/HierarchyEditBundleTests.cs:25-31`, `:81-93`, `:156-192`, `:225-235`
- Build output: `Engine.Frontend/wwwroot/index.html` (generated only)

**Interfaces:**
- Consumes: `entity.reorder` from Task 5 and the flat DTO order from Task 4.
- Produces: a drop hint state `{ id, position }`, a `reorderEntity` handler, and insertion-line CSS.

- [x] **Step 1: Write the failing source-contract tests**

Add to `Engine.Frontend.Tests/HierarchyEditBundleTests.cs`:

```csharp
[Fact]
public void HierarchyDropBetweenRowsDispatchesEntityReorder()
{
    // Assert the bundle contains sendCommand("entity.reorder" with id,
    // targetId, and position from the pointer's row midpoint.
}

[Fact]
public void HierarchyDropOnRowStillReparents()
{
    // Assert the row button's existing onDrop still dispatches entity.reparent.
}

[Fact]
public void HierarchyDropHintCssDeclaresInsertionLine()
{
    // Assert a hierarchy insertion-line rule with a 2px line and before/after
    // positioning exists in the generated bundle.
}
```

Also add `"entity.reorder"` to `OWN_EVENT_SOURCES` assertions in the same test file.

- [x] **Step 2: Run tests to verify they fail**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~HierarchyEditBundleTests`
Expected: FAIL because no reorder dispatch or hint CSS exists.

- [x] **Step 3: Implement the drag behavior**

- Add `dropHint` state; in `.tree-row-shell` `onDragOver`, compute before/after from `event.clientY` versus the row midpoint and set the hint when the dragged entity is a valid sibling.
- Add `onDrop` on the shell that calls `entity.reorder` with `{ id: draggedId, targetId: rowId, position }`, then clears drag state. Keep the existing button-level `onDrop` for reparenting with `stopPropagation`.
- Add `"entity.reorder"` to `OWN_EVENT_SOURCES`.
- Add a small two-state insertion-line style for before/after hints without changing reparent-target styling.

- [x] **Step 4: Rebuild the frontend and run tests**

Run: `npm.cmd run build` in `Engine.Frontend/frontend`, then
`dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~HierarchyEditBundleTests`
Expected: PASS.

- [x] **Step 5: Record Task 6 in the ledger without committing**

Append RED/GREEN evidence and note that reparent behavior remains covered. Do not stage or commit.

---

### Task 7: Docs sync and full verification

**Files:**
- Modify: `docs/14-alpha-todo.md`, `docs/08-react-editor-boundary.md`, `docs/12-future-roadmap.md`, `Engine.Frontend/README.md`
- Modify: relevant built-in tool READMEs from earlier tasks
- Ledger: `.superpowers/sdd/2026-11-28-react-tool-ux-followups/progress.md`

**Interfaces:**
- Consumes: all six prior tasks.
- Produces: honest status text, exact `path:line` citations, updated command counts (map 9, total 59), and final verification evidence.

- [x] **Step 1: Update docs from source**

Run the `t2d-doc-sync` workflow. Update status badges and citations for: nine map commands including `map.tile.select`; bounded tool-panel CSS; editor-settings hierarchy order; `entity.reorder`; A12 still open; no scene DTO/engine changes. Add a link to the approved design from the affected status paragraphs.

- [x] **Step 2: Run full verification**

Run: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`
Expected: eight projects built, zero errors, all suites green with updated test counts.

Run: `git -c core.safecrlf=false diff --check`
Expected: no output.

Run the Markdown link checker over all changed docs.
Expected: `All relative Markdown links resolve`.

Run: `& 'D:\GameDevelopment\Tesseract2D\.opencode\skills\impeccable\scripts\impeccable.cmd' detect --json --changed`
Expected: record any new findings; separate the two known pre-existing theme-shell findings.

- [x] **Step 3: Browser smoke**

Load the tilemap, assets, and inspector tool windows in the in-app browser at small and default sizes. Confirm inner scrolling and bottom inset. If the Photino bridge is unavailable, record that limitation and rely on the generated-bundle source-contract tests.

- [x] **Step 4: Final ledger and safety check**

Append a final Task 7 ruling with the exact full-run counts and browser outcome. Confirm `git log -1 --oneline` is still `6ba8da0 started setting up react` and staged count is `0`.

- [x] **Step 5: Record Task 7 in the ledger without committing**

Append the final ruling. Do not stage or commit.
