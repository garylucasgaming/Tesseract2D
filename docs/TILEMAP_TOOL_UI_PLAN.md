# Tilemap Tool UI — Refactor Plan

Plan for restructuring `Engine.Frontend/frontend/src/components/TilemapTool.jsx` presentation only. **No behavioral changes**: every state variable, command id, event subscription, and command payload stays exactly as is. This doc is the plan; subsystem status lives in `docs/00-status-and-scope.md`.

## Problem statement

After the tilemap refactor phases (1–6) the tool grew to ~1,870 lines with eight functional areas, but only the original ones are styled: `styles.css` has a scoped `.tilemap-tool` block (~:2929-3085, plus shared `.tool-window` button/input styling keyed to specific selectors ~:4330-4800) covering `.tilemap-field`, `.tilemap-size-form`, `.tilemap-paint-form`, `.tile-value-editor`, `.tile-picker`, `.tilesheet-preview`. Everything added later (map list rows, tools row, brush-size row, undo/copy/paste row, animation editor, cell data editor, smart tiling panel) renders with ad-hoc inline styles or unstyled class names (`tilemap-grid-warning`, map rows, family rows), producing:

- Buttons that don't match the tool-window button treatment other tools get.
- Content clipped/overflowing the window — sections unreachable without scrolling into a broken layout.
- The tilesheet tile selector visually squished (grid columns collapsing).

## Conventions to follow (verified in repo)

- Labels: `<span className="micro-label">FIELD NAME</span>` (uppercase micro-labels), as in `HierarchyTool.jsx`.
- Buttons: get the shared `.tool-window` treatment by joining scoped selectors — existing pattern is per-section button selectors like `.tilemap-tool .tilemap-size-form button, .tilemap-tool .tilemap-paint-form button, .tile-value-editor button, .paint-mode-toggle` (`styles.css:4593-4633`). New button groups must be added to those same selector lists (or their own equivalent rules) so hover/focus/disabled/`::before` states match.
- Inputs: reuse `.tilemap-field` label+input pattern (`styles.css:2947-2959`).
- Sections: scoped, clearly named classes (`.tilemap-<area>-*`), CSS kept inside the existing `.tilemap-tool` scope.
- Reference tools: `HierarchyTool.jsx`, `DatabaseTool.jsx` (`database-toolbar`, `database-field`, `database-cell-editor` patterns).

## Layout target (top → bottom)

1. **Maps** — map list panel (radio = edit target, checkbox = visible, ↑/↓ reorder, per-row duplicate/rename/delete, header `+`), then the size/scale/grid-type form.
2. **Tile value editor** — tilesheet preview (fixed, scrollable if large) + selected-tile/value row + per-row data (Tile data selected type).
3. **Tile animation** (collapsible, only when a tile is selected).
4. **Cell data** (collapsible).
5. **Smart tiling** (collapsible — the largest area: ruleset path, families, template region, overrides, variants, slot preview).
6. **Tools** row (paint/eraser/rect/flood/line/eyedropper/select + brush size + undo/redo/copy/paste) — pinned at the top or bottom of the window (pick what matches other tools; paint mode toggle stays prominent).

Collapsible sections: a small header row with a chevron (button + `aria-expanded`), state in `useState`, default open for Maps + Tile value editor, default closed for Smart tiling/Cell data/Animation unless active. No `styles.css` edits outside the `.tilemap-tool` scope.

## Fix list

- **Tile selector squish:** the tilesheet preview grid must not shrink below readable cells — give `.tilesheet-preview`/`.tile-picker` a stable min size, horizontal scroll for wide sheets, and keep the preview cells square (`aspect-ratio` or fixed cell px). Verify at narrow window widths (the window default is 320px wide).
- **Window scroll:** the tool body must scroll cleanly end-to-end (`.tool-window` scrollbar styling already exists); no clipped sections, no double scrollbars.
- **Buttons:** every button in the tool gets the standard tool-window button treatment; destructive buttons (delete/remove) keep a distinct tone if other tools have one — check `.hierarchy-button:disabled`/danger conventions first; if none exists, keep the standard treatment.
- **Warnings** (`tilemap-grid-warning`, errors): use the existing `.tilemap-error` pattern for both.
- **Consistency pass:** replace ad-hoc inline `style={{...}}` layout hacks with scoped classes where practical (inline styles only for computed values like sheet background positions, which legitimately need dynamic values).

## Constraints & conflict avoidance

- `styles.css`, `ToolHost.jsx`, `EditorShell.jsx` are in flight by a concurrent task — **strictly additive CSS edits** (extend the existing `.tilemap-tool` block and its shared selector lists; never restructure other tools' rules), and no JSX outside `TilemapTool.jsx`.
- Do not rename state variables, command ids, or strings asserted by tests: `Engine.Frontend.Tests/TilemapBundleTests.cs` and `ToolHeaderAndCommandContractTests.cs` assert JSX source slices (e.g. `"const maps ="` end-markers). Update the tests only if the asserted slice markers legitimately move.
- `wwwroot/index.html` is generated — final step: `npm.cmd run build` in `Engine.Frontend/frontend` (runs generate:theme, vite build, inline, render smoke).

## Verification

- `npm.cmd run build` in `Engine.Frontend/frontend` — render smoke must PASS.
- `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj` — full suite green (source-assertion tests updated only where their markers moved).
- Visual check is manual (user); the subagent must validate layout purely via build + smoke + tests and by reviewing the JSX structure.
