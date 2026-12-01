# React core tools Alpha completion plan

**Goal:** Finish the core React/Photino editor tools to practical WinForms parity for Alpha v1: inspector add/remove and scrolling, Unity-like hierarchy editing, database selection/inline editing, input binding editing, Explorer-like assets with templates and OS/editor open actions, removal of the duplicate Project tool, practical tool geometry, and a reliable tool-chip close state.

**Status:** Approved for inline execution. A12 content-pipeline acceptance is not claimed until the final evidence pass.

## Global constraints

- Alpha v1, DesktopGL, 2D only.
- TDD for every implementation task: RED observed, then minimal GREEN implementation, then the project suite.
- No commits, staging, pushes, pulls, resets, cleans, merges, or worktrees; HEAD must remain `6ba8da0702bb4733784483ae5142592486ac34be`, staged count `0`.
- No changes under `Engine/`, `Editor/`, `GISM/`, `MockGame`, `.mgcb`, `BuildContent.targets`, or content output paths. No new engine-to-editor coupling.
- WinForms is frozen and is the read-only behavior reference.
- Frontend source changes require `npm.cmd run build`; never hand-edit `Engine.Frontend/wwwroot/index.html`.
- Full verification at the end: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1` and `git -c core.safecrlf=false diff --check`.
- Live smokes use temp project copies, WebView2 click-to-focus, separate tool-window HWNDs, and honest UIA limitations.

## Approved decisions

- All listed UI/UX notes are in Alpha v1 scope.
- The `project` tool is removed; `assets` becomes the single file/browser tool.
- Practical default geometry: hierarchy/inspector/tilemap `320×720`; console/assets/database `720×360`. Saved geometry always wins.
- Double-clicking `.scene` in Assets calls `scene.activate`; other files open with the OS shell. Right-click can reveal the selected path in Explorer.
- New backend commands stay in `Editor.Backend`.

## Interfaces and shared work

- Tasks 1→2: component commands/DTOs are consumed by the inspector UI.
- Tasks 6→7→8: file path validation and manifests are consumed by template and Assets work.
- Task 9 consumes tool ids/manifests shared with Tasks 2, 3, 4, 5, 8, and 10.
- Task 10 consumes the final set of seven built-in tool ids.
- All frontend tasks share the generated bundle; rebuild before bundle tests.

## Task 1: Component backend commands

**Files:** `Editor.Backend/Scenes/EditorSceneSession.cs`, new `Editor.Backend/Scenes/ComponentCommands.cs`, new DTOs, `Editor.Backend.Tests/ComponentCommandsTests.cs`, `Engine.Frontend/Host/EditorBackendHost.cs`, `Engine.Frontend.Tests/EditorBackendHostTests.cs`, `Engine.Frontend/tools/builtins/inspector/tool.json`.

- [ ] Step 1 (RED): add backend tests for `component.types.list`, `component.add`, `component.remove`; reject unknown type, duplicate add, missing entity, and `TransformComponent` removal. Run them and observe the expected failures.
- [ ] Step 2 (GREEN): reflect concrete `GameComponent` types with public parameterless constructors, exclude `TransformComponent`, mutate via `GameObject.AddComponent`/`RemoveComponent`, emit hierarchy/selection events, mark commands dirty.
- [ ] Step 3 (RED→GREEN): add host command registration assertions and the inspector manifest command entries.
- [ ] Step 4: run backend and frontend suites; all tests pass.

## Task 2: Inspector scrolling and component controls

**Files:** `Engine.Frontend/frontend/src/components/InspectorTool.jsx`, `Engine.Frontend/frontend/src/styles.css`, `Engine.Frontend.Tests/InspectorBundleTests.cs`.

- [ ] Step 1 (RED): extend bundle/source tests to require a scrolling card container and top Add/Remove controls. Observe failure.
- [ ] Step 2 (GREEN): add Add dropdown from `component.types.list`, disable already-attached types, disable Remove for `TransformComponent`, refresh from returned hierarchy DTO.
- [ ] Step 3: rebuild with `npm.cmd run build`; run frontend suite.

## Task 3: Hierarchy tree, drag/drop, context menu

**Files:** `Engine.Frontend/frontend/src/components/HierarchyTool.jsx`, `styles.css`, `Engine.Frontend.Tests/HierarchyEditBundleTests.cs`.

- [ ] Step 1 (RED): tests require expand/collapse, `draggable`, drop targets, context-menu labels, and descendant cycle protection.
- [ ] Step 2 (GREEN): render nested tree from `parentId`; context menu Create Empty / Rename / Reparent to Root / Delete / Clear Selection; drag/drop calls `entity.reparent` with cycle protection.
- [ ] Step 3: rebuild and run frontend suite; live smoke on a temp project copy.

## Task 4: Database selector, inline editing, compact row editor

**Files:** `Engine.Frontend/frontend/src/components/DatabaseTool.jsx`, `styles.css`, `Engine.Frontend.Tests/DatabaseToolBundleTests.cs`.

- [ ] Step 1 (RED): tests require a database `<select>`, current-database indicator, editable table cells, and compact row editor.
- [ ] Step 2 (GREEN): selection drives `database.describe`; cell edits commit through `database.row.set` on blur/Enter; boolean/enum cells use native controls; row editor becomes a narrow detail strip.
- [ ] Step 3: rebuild and run frontend suite; live database smoke.

## Task 5: Input Actions inline binding

**Files:** `Engine.Frontend/frontend/src/components/InputActionsTool.jsx`, `styles.css`, `Engine.Frontend.Tests/InputActionsBundleTests.cs`.

- [ ] Step 1 (RED): tests require a clickable binding cell, inline commit, and removal of ambiguous bottom fields.
- [ ] Step 2 (GREEN): click binding cell → input; Enter/blur sends `input.action.set`; retain `input.action.save`; make action scope explicit.
- [ ] Step 3: rebuild and run frontend suite; live smoke verifying config persistence.

## Task 6: File rename, open, reveal commands

**Files:** `Editor.Backend/Files/ProjectFileCommands.cs`, `Editor.Backend.Tests/ProjectFileCommandsTests.cs`, `Engine.Frontend/tools/builtins/assets/tool.json`, `Engine.Frontend.Tests/ProjectBrowserBundleTests.cs`.

- [ ] Step 1 (RED): tests for `files.rename`, `files.open`, `files.reveal`; rooted paths, `..`, and reparse points rejected; no process launch on failure.
- [ ] Step 2 (GREEN): reuse `Resolve` containment; inject a process-launch seam; shell-open files; Explorer `/select`; canonical relative rename paths.
- [ ] Step 3 (RED→GREEN): replace the old forbidden command-id list with the approved assets command set.
- [ ] Step 4: run backend and frontend suites.

## Task 7: File templates

**Files:** new `Editor.Backend/Files/FileTemplateService.cs`, `ProjectFileCommands.cs`, backend tests, assets manifest and bundle tests.

- [ ] Step 1 (RED): tests for `files.createTemplate` kinds Component / DataComponent / SystemComponent / Manager / Script; reject invalid class names and duplicate paths.
- [ ] Step 2 (GREEN): safe path logic and template bodies mirror frozen `Editor/Templates/.cs/*.tmpl` behavior without modifying `Editor/`.
- [ ] Step 3: run backend tests and generated-bundle assertions for context-menu labels.

## Task 8: Assets browser Explorer redesign

**Files:** `Engine.Frontend/frontend/src/components/AssetsBrowserTool.jsx`, `styles.css`, `Engine.Frontend.Tests/AssetsBrowserBundleTests.cs`, assets manifest.

- [ ] Step 1 (RED): tests require folder tree, child loading, breadcrumbs, context menu, double-click handling, and approved command set.
- [ ] Step 2 (GREEN): tree pane + details pane; folders expand/navigate via `files.list`; right-click New Folder / Rename / Delete / Open / Reveal / New C# templates; `.scene` calls `scene.activate`; other files call `files.open`; metadata preview remains honest.
- [ ] Step 3: rebuild, run frontend suite, live Photino smoke.

## Task 9: Remove the Project tool

**Files:** `Editor.Backend/Tools/BuiltInToolIds.cs`, `ToolHost.jsx`, project tests/manifests/docs, `ToolSession.cs`, `styles.css`.

- [ ] Step 1 (RED): tests assert seven built-in ids and no `ProjectBrowserTool` route.
- [ ] Step 2 (GREEN): delete the project component/manifest/tests, prune the id from `BuiltInToolIds.All` and stale persisted ids, update docs/styles.
- [ ] Step 3: run backend and frontend suites.

## Task 10: Default tool geometry

**Files:** `ToolManifestDto.cs`, `ToolManifestLoader.cs`, `ToolSession.cs`, seven `tool.json` files, loader/session tests.

- [ ] Step 1 (RED): tests for `defaultGeometry` parsing and fallback only when saved geometry is absent.
- [ ] Step 2 (GREEN): add `DefaultGeometry`, set approved sizes, pass defaults into window creation; persisted geometry wins.
- [ ] Step 3: run loader/session tests and live window-size smoke.

## Task 11: Tool-chip close race

**Files:** `Engine.Frontend/frontend/src/components/EditorShell.jsx`, source-contract test, native-close smoke script.

- [ ] Step 1 (RED): test requires request sequencing on `refreshTools`; live script reproduces native close leaving a stale chip.
- [ ] Step 2 (GREEN): add a request token so late `tools.list` responses cannot overwrite newer state; keep `ToolClosed` refresh.
- [ ] Step 3: run bundle/source test and live native-close smoke.

## Task 12: Docs, A12 evidence, and final gates

**Files:** `docs/14-alpha-todo.md`, `docs/08-react-editor-boundary.md`, `docs/12-future-roadmap.md`, `Engine.Frontend/README.md`, final report.

- [ ] Step 1: update A5–A11 records with new behavior and exact `path:line` citations.
- [ ] Step 2: run `npm.cmd run build`, `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`, and `git -c core.safecrlf=false diff --check`.
- [ ] Step 3: live-smoke changed tools on temp project copies with WebView2 click-to-focus and separate HWND handling.
- [ ] Step 4: dispatch fresh `t2d-reviewer` and `t2d-doc-auditor` gates.
- [ ] Step 5: preserve HEAD/staged invariants; do not claim A12 acceptance until evidence exists.

## Handoff

This plan reopens A5–A11 and ends with a fresh A12/gate pass. No commit steps are included because the partner explicitly forbade git mutations.
