# React tool UX closeout — design

**Status:** Approved (approach A, 2026-11-28)  
**Owner:** Alpha v1 React editor  
**Scope:** Hierarchy, Inspector, Database, Assets, Tilemap, entity/file icons, live viewport

## Intent

The landed React tools work, but several interactions fight the user: hierarchy rows are cramped and carry redundant component text, Inspector fields cannot be edited naturally, Database has a duplicate editor panel, Assets hides files in a side list, Tilemap exposes confusing per-cell controls, and the native viewport still draws placeholders. This design replaces those interactions with direct, resize-aware equivalents while preserving WinForms semantics where they exist.

## Goals

- Make every tool fill and resize with its window without horizontal truncation.
- Put the primary object in the primary surface: entity tree, component cards, database grid, asset tree.
- Use direct manipulation: double-click to rename, drag to root to unparent, Enter/blur to commit, per-card X to remove.
- Match WinForms tile semantics: tile type/data binding and custom value are per tileset tile index; grid cells store values.
- Add minimal authored SVG icons for entities/files, with color selection.
- Connect the MonoGame viewport to the backend-owned scene without creating a second scene host.
- Keep A12 open; this work is not an end-to-end acceptance claim.

## Non-goals

- No WinForms edits; it remains the behavioral reference only.
- No `Engine.Core` behavior changes, engine→editor coupling, GISM, `MockGame`, `.mgcb`, or content output-path work.
- No new 3D, networking, Lua, localization feature, or non-DesktopGL target.
- No commit, staging, push, pull, merge, reset, clean, or PR in this pass.

## Constraints

- DesktopGL, Alpha v1, 2D only.
- Frontend rebuild only with `npm.cmd run build`; never hand-edit `Engine.Frontend/wwwroot/index.html`.
- Full verification: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1` and `git -c core.safecrlf=false diff --check`.
- TDD: failing source-contract test → observed RED → minimal implementation → observed GREEN.
- Live UI limits: browser/DOM runner does not exist; React behavior is pinned by C# source-contract tests plus live Photino smokes where UIA can drive them.
- Icons are authored SVG, not Unicode glyphs or emoji.

## Approaches considered

1. **Tool-first, viewport last (approved).** Fix the tool UX and tilemap/icons first, then port the viewport in a separate high-risk phase. Smallest diffs and fastest usable improvements.
2. **Viewport-first.** Unblock live scene painting earlier, but delays visible tool fixes and combines thread/session risk with UI churn.
3. **One integrated pass.** Single rebuild/review, but too large a diff to verify safely.

## Decisions

### Track 1 — Tool UX

- Hierarchy becomes a full-width tree with no component-summary text and no double indentation. The selected-entity rename/parent panel is removed; double-click starts inline rename; dropping a row on blank tree area calls `entity.reparent` with `parentId: null`.
- Inspector receives a real scroll region by fixing ancestor `min-height`. GameObject Name becomes editable via `entity.rename`. Text/number property fields hold a draft and commit on Enter/blur through `property.set`. Per-card X calls `component.remove`; TransformComponent remains non-removable.
- Database drops the row editor panel and uses one primary grid. Default geometry is enlarged and a native minimum size is enforced by clamping saved/current geometry, not by overwriting a user's larger window.
- Assets drops the separate asset list/details pane. The folder tree becomes the primary surface and includes file leaves. Breadcrumbs, filter, context actions, and metadata preview remain. Icons are derived from kind/extension.

### Track 2 — Tilemap

- Rename “Tile database row” to “Tile Type”; serialized data is unchanged and remains per tileset tile index.
- Add a clean backend selection/value path so setting a tile type/custom value no longer abuses `map.tile.size` or writes a map cell by mistake.
- The preview overlay shows the selected tile's custom value, as WinForms does, not the raw cell index.
- “Paint selected tile” becomes a real mode toggle; Cell X/Y are labelled as grid column/row.

### Track 3 — Icons

- Built-in entity shapes: circle, square, rhombus, triangle, drawn as authored inline SVG with a color picker.
- Default choice is **editor-only metadata** in user settings keyed by scene path + entity ID; no engine serialization change. This remains the builder's call unless the human partner overrides it.
- Custom entity icons are project-local image files under a conventional editor icon folder, referenced by relative path and returned to the webview as a validated data URL.
- Asset icons are derived from `kind` and extension; no per-file DTO field is added.

### Track 4 — Live viewport

- Keep the React slot → controller → coordinator → `FrontendGame` placement pipeline.
- Keep one backend-owned `GameHost`; inject a frontend `IFrameRenderer` and a narrow frame driver rather than constructing a second scene.
- Port WinForms render order, camera/viewport setup, play-state gating, fixed-step accumulator, and selection/gizmo semantics into frontend-owned code.
- Add viewport input/selection commands only when Track 4 starts.

## Execution order

1. Track 1: tool UX sweep (current plan).
2. Track 2: tilemap semantics.
3. Track 3: icons.
4. Track 4: live viewport.

## Risks and mitigations

- **Source-contract drift:** generated bundle must be rebuilt after every React edit; update tests that pin removed panels/tokens.
- **React commit races:** preserve the database queue/generation guards and add equivalent draft guards to Inspector and Hierarchy rename.
- **Saved tool geometry:** clamp to a minimum rather than replacing a user's saved size.
- **Icon scope creep:** keep custom icons editor-only unless explicitly asked to serialize them into the engine scene.
- **Viewport thread affinity:** defer to Track 4 and keep mutation/frame work on one owner.
