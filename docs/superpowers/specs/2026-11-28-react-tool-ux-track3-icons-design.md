# React tool UX Track 3 — entity icons design

**Status:** Approved (2026-11-28)  
**Owner:** Alpha v1 React editor  
**Scope:** Hierarchy entity icons; asset icons are already landed in Track 1

## Intent

Track 1 landed authored SVG icons for Assets file/folder leaves, but Hierarchy still renders every entity with the same Unicode diamond. The approved UX design calls for a small set of authored SVG entity shapes, a color picker, and optional project-local custom images. The user chose editor-only persistence, so this work must not change engine serialization or the scene DTO.

## Goals

- Replace the Hierarchy diamond with authored inline SVG shapes: circle, square, rhombus, triangle.
- Let the user pick a shape color with `<input type="color">`.
- Let the user choose a project-local custom image and render it from a validated data URL.
- Persist the assignment in editor user settings keyed by active scene path and entity ID.
- Keep the icon picker scoped to the selected entity without restoring the removed rename/parent panel.

## Non-goals

- No `Engine.Core` change, engine-to-editor coupling, scene/entity DTO field, or manifest schema change.
- No WinForms change; it remains the behavior reference only.
- No image-import command in Alpha: custom image files are placed manually in `<projectRoot>/Editor/Icons` and the picker only lists them.
- No content-pipeline, `.mgcb`, `BuildContent.targets`, `MockGame`, GISM, 3D, networking, Lua, Vulkan, or localization work.
- No commit, staging, push, pull, merge, reset, clean, or PR.

## Constraints

- DesktopGL, Alpha v1, 2D only.
- Frontend rebuild only with `npm.cmd run build`; never hand-edit `Engine.Frontend/wwwroot/index.html`.
- TDD: failing source-contract/backend test → observed RED → minimal implementation → observed GREEN.
- No JS DOM runner exists; React behavior is pinned by C# source-contract tests.
- Icons are authored SVG or validated image data URLs, not Unicode glyphs or emoji.
- Full verification: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1` and `git -c core.safecrlf=false diff --check`.

## Approaches considered

1. **Backend-owned icon service and commands (chosen).** Add `EntityIconService` over `UserSettingsService`, two DTO commands, and React rendering/controls. Persistent, source-testable, and keeps validation on the .NET side. Cost: two new command ids and a settings DTO field.
2. **Settings-only shapes and color.** Reuse `settings.load`/`settings.save` and omit custom images. Smaller, but drops a requirement from the approved design.
3. **Frontend-only local state.** Keep choices in React/browser storage. Smallest, but bypasses editor settings and provides no validated image-data contract.

## Decisions

### Persistence

- Add an optional `EntityIconsByScene` dictionary to `UserSettingsDto`: outer key is the project-relative active scene path with `/` separators; inner key is the entity ID string. Missing/old settings files default to an empty map; schema version stays at 2 because this is additive and normalized on load.
- Add `Editor.Backend/Settings/EntityIconService.cs`. It owns key normalization, validation, and `UserSettingsService.LoadAsync`/`SaveAsync` calls. It never touches a live engine object.
- Stored assignment: `shape` (`default`, `circle`, `square`, `rhombus`, `triangle`), `color` (`#RRGGBB` or null), and `imageRelativePath` (relative to `<projectRoot>/Editor/Icons` or null). A custom image wins over shape/color at render time.
- `entity.icon.set` uses full replacement semantics: omitted optional fields become `default`/null. Picking a shape or color therefore clears a previously assigned custom image unless `imageRelativePath` is supplied too. "Use default icon" sends `shape=default` with a null path.
- `UserSettingsService.Normalize` sanitizes syntax for every assignment: invalid shape names, invalid colors, rooted paths, `..` segments, and entries with no usable fields are dropped. `EntityIconService` remains the source of truth for filesystem existence, MIME, size, and canonical containment. A crafted `settings.save` cannot persist an invalid path string.

### Commands

Register two commands in `Editor.Backend/Settings/EntityIconCommands.cs`:

- `entity.icon.get`: optional `entityId`; returns `{ scenePath, icons, images }`. `icons` is a map from entity ID to icon view for the whole active scene, so every Hierarchy row can render without one request per row; an `entityId` narrows the map to that entity. Each icon view includes the resolved `imageDataUrl` for a custom image and an `imageIssue` string when a stored file is missing or invalid. `images` lists available relative paths under `<projectRoot>/Editor/Icons`. Non-mutating, no `SettingsChanged`.
- `entity.icon.set`: required `entityId`; accepts optional `shape`, `color`, and `imageRelativePath`; returns the same icon view as `get` for that entity. Writes settings only, emits `SettingsChanged`, is not undoable, and does not mark the scene dirty.

Both commands require an active scene from `EditorSceneSession`. `set` must reject an unknown entity ID via `TryGetEntity`; `get` filters its scene-wide map to IDs still present in the active scene.

### Custom image validation

- Resolve only top-level files under `<projectRoot>/Editor/Icons`; enumeration is non-recursive and paths such as `characters/hero.png` are rejected. Reject rooted paths, `..`, paths that canonicalize outside that folder, and symlink/junction escapes where detectable.
- Allow only `.png`, `.jpg`, `.jpeg`, `.gif`, and `.webp`, with magic-byte checks and a 256 KiB size cap. Return `data:<mime>;base64,<bytes>`; no arbitrary file content reaches the webview.
- A missing or invalid stored image does not throw and does not mutate settings: `get` returns the default shape plus `imageIssue`, so the assignment can recover if the file is restored. `set` rejects invalid candidates so a bad assignment cannot be persisted.

### React

- Add `entityIcon(entityId, icon)` in `HierarchyTool.jsx`: return an inline SVG for default/shape icons, or an `<img>` with the validated data URL for a custom image.
- Replace the `<span className="tree-icon">◆</span>` in hierarchy rows with this helper.
- Add a compact picker available from the selected entity row: shape buttons, color input, custom-image select populated from `images`, and a "Use default icon" action. Do not restore the removed rename/parent panel.
- Read the scene-wide map via `entity.icon.get` on mount and on scene change; selection only picks the current icon for the picker. Write via `entity.icon.set` and update the returned entry in the map. Guard stale responses with a request token. Show a short hint that custom files are placed manually in `Editor/Icons`.
- Add scoped CSS under `.hierarchy-tool`; no global theme change.

### Tool contract and docs

- Add `entity.icon.get`/`entity.icon.set` and `SettingsChanged` to the Hierarchy manifest and README, so built-in manifest tests stay green.
- Update registered command counts from 55 ids (54 catalog + `command.describe`) to 57 ids (56 catalog + `command.describe`) and list the two ids in `EditorBackendHostTests.HostRegistersEveryRequiredCommand`.
- Update `docs/14-alpha-todo.md`, `docs/08-react-editor-boundary.md`, `Engine.Frontend/README.md`, and a Track 3 ledger/plan. Keep A12, icon custom-image limits, and live engine-scene rendering caveats explicit.

### Tests

- `Editor.Backend.Tests/UserSettingsTests.cs`: icon map round-trip, syntax normalization, and old settings compatibility.
- New `Editor.Backend.Tests/EntityIconCommandsTests.cs`: scene-wide get, set/read-back, full-replacement/clear semantics, custom image data URL, traversal/subdirectory/invalid MIME/oversize rejection, stale image fallback without mutation, unknown entity, and no dirty/undo mutation.
- New `Engine.Frontend.Tests/EntityIconBundleTests.cs`: shipped hierarchy source/bundle contains authored SVG shapes, color picker, custom-image control, both command ids, and no Unicode diamond in `HierarchyTool.jsx`.
- `Engine.Frontend.Tests/EditorBackendHostTests.cs`: two new ids and 57 total ids.
- Rebuild the bundle after React edits and run the full build.

## What is left to the builder

- Exact class/method names, file layout, CSS class names, and test names are builder calls as long as the behavior above holds.
- The default shape is builder's call; preserve the current visual weight while replacing the glyph with SVG.
- The picker's exact open/close affordance is a builder call if it stays scoped to the selected row and does not restore the removed panel.
