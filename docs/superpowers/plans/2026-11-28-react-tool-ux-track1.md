# React Tool UX Track 1 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make Hierarchy, Inspector, Database, and Assets direct, resize-aware tools while preserving DTO-only backend boundaries.

**Architecture:** Edit React source components and CSS, update C# source-contract tests that read both source and the generated bundle, then regenerate `Engine.Frontend/wwwroot/index.html` with `npm.cmd run build`. Add a small tool-window minimum-size contract for Database; no engine behavior changes.

**Tech Stack:** React 19, Vite 8, xUnit, Photino, YamlDotNet-free DTO commands, PowerShell build script.

**Spec:** `docs/superpowers/specs/2026-11-28-react-tool-ux-design.md`

## Global Constraints

- Alpha v1, DesktopGL, 2D only.
- Do not modify `Engine/`, WinForms, `GISM/`, `MockGame`, `.mgcb`, `BuildContent.targets`, or content output paths.
- Do not commit, stage, push, pull, merge, reset, clean, or open a PR.
- Frontend source changes require `npm.cmd run build`; never hand-edit `Engine.Frontend/wwwroot/index.html`.
- Full verification: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1` and `git -c core.safecrlf=false diff --check`.
- A12 remains open; this is tool UX evidence only.
- Text UI tests are C# source-contract tests because no JS DOM runner exists.
- Icons in this track are CSS/SVG only where needed; custom icon persistence is Track 3.

## Review Focus

- Deep hierarchy rows must not squeeze names into truncation: `HierarchySourceRendersFullWidthTreeWithoutComponentSummary`.
- Dragging onto blank tree space must clear the parent, not reparent to a stale target: `HierarchySourceSupportsRootDropAndDoubleClickRename`.
- Inspector text/number edits must not call `property.set` on every keystroke: `InspectorSourceDraftsTextAndNumberFieldsUntilEnterOrBlur`.
- Inspector scrolling must survive narrow/short windows: `ShippedBundleKeepsInspectorScrollRegionFillable`.
- Database removal of the row editor must not break queued commits or failed-edit dismissal: existing commit-queue tests retained and retargeted.
- Assets tree must show files as leaves; no hidden list pane or forbidden file access: `AssetsSourceRendersFilesInPrimaryTree`.
- Saved Database geometry smaller than the UI floor must be clamped, not silently used: `ToolSessionClampsGeometryToManifestMinimum`.

---

### Task 1: Hierarchy direct-edit cleanup

**Files:**
- Modify: `Engine.Frontend/frontend/src/components/HierarchyTool.jsx`
- Modify: `Engine.Frontend/frontend/src/styles.css`
- Modify: `Engine.Frontend.Tests/HierarchyEditBundleTests.cs`
- Modify: `Engine.Frontend/tools/builtins/hierarchy/views.json` only if stale panel tokens remain

**Interfaces:**
- Consumes: `hierarchy.refresh`, `selection.set`, `entity.rename`, `entity.reparent`, `entity.add`, `entity.delete`.
- Produces: inline rename path and root-drop path that later source contracts can detect.

- [ ] **Step 1: Write failing tests**

Replace stale selected-panel assertions in `HierarchyEditBundleTests.cs` and add:
- `HierarchySourceRemovesSelectedRenameParentPanel`: source does not contain `hierarchy-selected-controls`, `New parent`, or `Reparent` button label; still contains `entity.rename`, `entity.reparent`, `Create Empty`, `Delete`, `Clear Selection`.
- `HierarchySourceRendersFullWidthTreeWithoutComponentSummary`: source does not render `componentTypeNames` in row text; CSS rule `.hierarchy-tool .tree-row` has `min-width: 0`; no `.hierarchy-summary` token.
- `HierarchySourceSupportsRootDropAndDoubleClickRename`: source contains `onDoubleClick`, `parentId: null`, `onDragOver` and `onDrop` on the tree-list element, plus `renamingId`.

- [ ] **Step 2: Run tests to verify RED**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~HierarchyEditBundleTests`
Expected: FAIL on the new assertions.

- [ ] **Step 3: Implement minimal Hierarchy changes**

In `HierarchyTool.jsx`: remove the selected rename/parent controls block; keep Delete/Clear Selection in the context menu; add `renamingId` state and inline `<input>` in the row on double-click; commit on Enter/blur with `entity.rename`; add `onDragOver`/`onDrop` to `.tree-list` sending `entity.reparent` with `parentId: null`; remove component-summary text from rows. In `styles.css`: remove `.hierarchy-summary`, remove double indentation, and make rows fill available width.

- [ ] **Step 4: Rebuild the frontend bundle**

Run: `npm.cmd run build` in `Engine.Frontend/frontend`.
Expected: successful build; `Engine.Frontend/wwwroot/index.html` regenerated.

- [ ] **Step 5: Run tests to verify GREEN**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~HierarchyEditBundleTests`
Expected: PASS.

---

### Task 2: Inspector cards, editable fields, and scroll

**Files:**
- Modify: `Engine.Frontend/frontend/src/components/InspectorTool.jsx`
- Modify: `Engine.Frontend/frontend/src/styles.css`
- Modify: `Engine.Frontend.Tests/InspectorBundleTests.cs`

**Interfaces:**
- Consumes: `entity.rename`, `component.remove`, `property.set`, `hierarchy.refresh`, `property.describe`, `property.get`.
- Produces: per-card remove path and draft-commit field path.

- [ ] **Step 1: Write failing tests**

Update `InspectorBundleTests.cs`:
- Replace `ComponentActionTokens` requirement for a global `inspector-remove` button with `inspector-card-remove`, `Remove {shortTypeName}`, and `component.remove` in source.
- Add `InspectorSourceDraftsTextAndNumberFieldsUntilEnterOrBlur`: in the `InspectorField` source block, text/number `onChange` calls `setDraft`, `onBlur={commit}`, and `event.key !== 'Enter'` guard; no `onChange={(event) => commit(event.target.value)}`.
- Add `InspectorSourceEditsGameObjectNameThroughEntityRename`: source contains `entity.rename` and an editable GameObject name input.
- Extend `ShippedBundleScrollsInspectorCardsIndependently` to assert `.inspector-tool`, `.inspector-cards`, and a `min-height: 0` rule for the tool body.

- [ ] **Step 2: Run tests to verify RED**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~InspectorBundleTests`
Expected: FAIL on the new assertions.

- [ ] **Step 3: Implement minimal Inspector changes**

In `InspectorTool.jsx`: restructure card header into a `div` with collapse button plus separate X button; X calls `component.remove` with `{ entityId: selectedId, componentType: card.typeName }` and guards TransformComponent/busy. Make GameObject Name a controlled draft committing with `entity.rename`. Convert text/number `InspectorField` inputs to draft state with Enter/blur commit; leave checkbox/enum/GameEvent immediate semantics. In CSS add `min-height: 0` to `.inspector-tool` and its card-list ancestors, and style `.inspector-card-remove`.

- [ ] **Step 4: Rebuild the frontend bundle**

Run: `npm.cmd run build` in `Engine.Frontend/frontend`.
Expected: successful build; generated bundle updated.

- [ ] **Step 5: Run tests to verify GREEN**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~InspectorBundleTests`
Expected: PASS.

---

### Task 3: Database row-editor removal

**Files:**
- Modify: `Engine.Frontend/frontend/src/components/DatabaseTool.jsx`
- Modify: `Engine.Frontend/frontend/src/styles.css`
- Modify: `Engine.Frontend.Tests/DatabaseToolBundleTests.cs`
- Modify: `Engine.Frontend/tools/builtins/database/README.md`

**Interfaces:**
- Consumes: existing `DatabaseCell`, `commitField`, `pendingCommitRef`, `failedCommitsRef`, `detailVersionRef`.
- Produces: one-grid database tool with all existing commit invariants intact.

- [ ] **Step 1: Write failing tests**

Update `DatabaseToolBundleTests.cs`:
- Remove `.database-row-editor` from `ScopedSelectors`.
- Replace `DatabaseRowEditorTextFieldsDraftUntilBlurOrEnter` and `DatabaseFieldCommitOnlyAdvancesAfterSuccessfulRowSet` with `DatabaseCellDraftsUntilBlurOrEnter` and `DatabaseCellCommitOnlyAdvancesAfterSuccessfulRowSet`, targeting the `DatabaseCell` block.
- Replace `DatabaseRowEditorIsACompactDetailStrip` with `DatabaseToolUsesSingleGridLayout`: source CSS `.database-tool` has one grid column and no `.database-row-editor` rule; bundle has no `.database-row-editor`.
- Keep every commit-queue, stale-database, failed-edit, and mount-guard test unchanged.

- [ ] **Step 2: Run tests to verify RED**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~DatabaseToolBundleTests`
Expected: FAIL on the new assertions only; commit-queue tests remain PASS.

- [ ] **Step 3: Implement minimal Database changes**

Remove the row-editor JSX and unused `DatabaseField` component. Keep `DatabaseCell` as the inline editor. Simplify `.database-tool` to one primary grid; delete `.database-row-editor` and `.database-editor-header` CSS while retaining `.database-field` for the create form. Update the README to describe inline row editing only.

- [ ] **Step 4: Rebuild the frontend bundle**

Run: `npm.cmd run build` in `Engine.Frontend/frontend`.
Expected: successful build; generated bundle updated.

- [ ] **Step 5: Run tests to verify GREEN**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~DatabaseToolBundleTests`
Expected: PASS, including all unchanged commit-queue tests.

---

### Task 4: Assets primary tree with file leaves

**Files:**
- Modify: `Engine.Frontend/frontend/src/components/AssetsBrowserTool.jsx`
- Modify: `Engine.Frontend/frontend/src/styles.css`
- Modify: `Engine.Frontend.Tests/AssetsBrowserBundleTests.cs`
- Modify: `Engine.Frontend/tools/builtins/assets/README.md`

**Interfaces:**
- Consumes: `files.list`, `files.createFolder`, `files.createFile`, `files.createTemplate`, `files.delete`, `files.rename`, `files.open`, `files.reveal`, `scene.activate`.
- Produces: one primary tree with folder and file rows; metadata preview retained.

- [ ] **Step 1: Write failing tests**

Update `AssetsBrowserBundleTests.cs`:
- Remove `.asset-list`, `.asset-details-pane`, and `Asset list` from scoped selectors/labels.
- Add `AssetsSourceRendersFilesInPrimaryTree`: `renderTreeRows` maps all cached entries, contains `entry.kind === 'folder'`, file rows call `openEntry`, and no `asset-details-pane` token.
- Add `AssetsSourceUsesAuthoredKindIcons`: source contains an `assetIcon` helper and inline `<svg`; no `<img`, `FileReader`, `fetch(`, or `window.fs`.
- Update `AssetsSourceImplementsExplorerTreeBreadcrumbsAndContextActions` to require `asset-tree-row`, `onDoubleClick`, `.scene`, `scene.activate`, and the context actions, but not `asset-details-pane`.

- [ ] **Step 2: Run tests to verify RED**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~AssetsBrowserBundleTests`
Expected: FAIL on the new assertions.

- [ ] **Step 3: Implement minimal Assets changes**

In `AssetsBrowserTool.jsx`: change `renderTreeRows()` to render all cached entries (folder rows expandable, file rows leaves); reuse `selectEntry`/`openEntry` for file rows; apply content-root filtering to tree rows; delete the `.asset-details-pane` JSX; add a small `assetIcon(entry)` helper returning inline SVG markup for folder/scene/database/image/script/generic file. In CSS make `.assets-browser-body` a two-column grid with tree first and optional metadata preview; delete `.asset-list`/`.asset-details-pane` rules; update the narrow breakpoint. Update README.

- [ ] **Step 4: Rebuild the frontend bundle**

Run: `npm.cmd run build` in `Engine.Frontend/frontend`.
Expected: successful build; generated bundle updated.

- [ ] **Step 5: Run tests to verify GREEN**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~AssetsBrowserBundleTests`
Expected: PASS.

---

### Task 5: Database initial and minimum tool window size

**Files:**
- Modify: `Editor.Backend/Settings/WindowGeometryDto.cs`
- Modify: `Editor.Backend/Tools/ToolManifestDto.cs`
- Modify: `Editor.Backend/Tools/ToolManifestLoader.cs`
- Modify: `Editor.Backend/Tools/ToolWindowDto.cs`
- Modify: `Editor.Backend/Tools/ToolSession.cs`
- Modify: `Engine.Frontend/Shell/PhotinoToolWindowFactory.cs`
- Modify: `Engine.Frontend/tools/builtins/database/tool.json`
- Modify: `Engine.Frontend.Tests/BuiltInToolManifestTests.cs`
- Modify: `Engine.Frontend.Tests/ToolSessionGeometryTests.cs`
- Modify: `Editor.Backend.Tests/ToolManifestLoaderTests.cs`

**Interfaces:**
- Consumes: manifest `defaultGeometry`; saved `WindowGeometryDto`.
- Produces: `MinWidth`/`MinHeight` on `ToolWindowDto`, applied by `PhotinoToolWindowFactory.MinSize`.

- [ ] **Step 1: Write failing tests**

Add or update:
- `ToolManifestLoaderAcceptsMinimumSize`: parser reads `minWidth: 720`, `minHeight: 420`; rejects zero/negative values.
- `BuiltInToolManifestTests.DatabaseHasUsableGeometry`: database default is `900x520` and minimum is `720x420`.
- `ToolSessionClampsGeometryToManifestMinimum`: saved `600x300` becomes `720x420`; saved `1100x800` is unchanged.

- [ ] **Step 2: Run tests to verify RED**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter FullyQualifiedName~ToolManifestLoaderTests`
Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter "FullyQualifiedName~BuiltInToolManifestTests|FullyQualifiedName~ToolSessionGeometryTests"`
Expected: FAIL on the new assertions.

- [ ] **Step 3: Implement minimal size contract**

Add `MinWidth`/`MinHeight` to `ToolManifestDto` and `ToolWindowDto`; parse and validate them in `ToolManifestLoader`; clamp resolved geometry in `ToolSession`; set `nativeWindow.MinSize` in `PhotinoToolWindowFactory`; set database `defaultGeometry` to `900x520` and `minWidth/minHeight` to `720/420`.

- [ ] **Step 4: Run tests to verify GREEN**

Run the same two commands from Step 2.
Expected: PASS.

---

### Task 6: Full verification and docs sync

**Files:**
- Modify: `docs/14-alpha-todo.md`
- Modify: `docs/08-react-editor-boundary.md`
- Modify: `.superpowers/sdd/2026-11-28-react-tool-ux-track1/progress.md` (create directory/file)

**Interfaces:**
- Consumes: all task results.
- Produces: honest status and evidence ledger.

- [ ] **Step 1: Run full build**

Run: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`
Expected: all eight projects build; Engine.Tests, Engine.Frontend.Tests, Editor.Backend.Tests all pass.

- [ ] **Step 2: Run diff check**

Run: `git -c core.safecrlf=false diff --check`
Expected: no output and exit code 0.

- [ ] **Step 3: Run Impeccable detector**

Run: `D:\GameDevelopment\Tesseract2D\.opencode\skills\impeccable\scripts\impeccable.cmd detect --json --changed`
Expected: no Blocker/High/Medium findings; log Low findings for later.

- [ ] **Step 4: Update docs and ledger**

Record exact counts, commands, caveat that A12 remains open, and that UIA limitations still apply. Do not claim viewport or tilemap work is landed.
