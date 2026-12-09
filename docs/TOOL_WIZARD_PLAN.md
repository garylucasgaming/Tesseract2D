# Tool Creation Wizard Plan

Status: **Implemented (2026-12-07).** Phases 1–3 landed (per-project `Tools/` dir, `tools.create`
service + command, React wizard) and Phase 4 verification passed (`ToolCreationServiceTests`,
`CreatedToolManifestTests`, host reset test). Tier-3 handlers and `contributes` remain design-only.
This doc is the working plan for the "Create Tool"
wizard (a workflow for creating simple, code-extensible editor tools, similar in spirit to
the built-in Sprite Editor / Graph Editor tools). It lives in the React/Photino host only;
the WinForms editor is frozen and receives nothing.

## Goal

Let a user create a new **project-local editor tool** from a guided wizard:

- The tool is a manifest-first tool (`tool.json`) written into `<ProjectRoot>/Tools/<id>/`.
- Declarative tools render immediately (existing `ToolPlaceholder` / declarative view path).
- `react`-surface tools render a placeholder until a body is added in code — the documented
  "extend in code" path. **No codegen**, no `contributes` (tier-3 handlers stay design-only,
  mirroring `docs/NODE_TOOL_PLAN.md`).

## Background (verified in source)

- A tool = a `tool.json` manifest loaded by `ToolManifestLoader`
  (`Editor.Backend/Tools/ToolManifestLoader.cs:34`); declarative view kinds are
  `button | list | form | keyValueGrid | status` (`:29`), surfaces `declarative | react` (`:19`).
- `ToolRegistry` owns built-ins + project search dirs and publishes a reload only if every
  directory loads cleanly; built-ins win id collisions in `Merge`
  (`Editor.Backend/Tools/ToolRegistry.cs:43`, `:51`).
- Lifecycle commands live in `ToolCommands` (`tools.list` / `tools.open` / `tools.close` /
  `tools.reload`, `Editor.Backend/Tools/ToolCommands.cs:25`), registered from
  `Engine.Frontend/Host/EditorBackendHost.cs`.
- Today project manifests load only from `AppContext.BaseDirectory\Tools`
  (`Engine.Frontend/Host/EditorBackendHost.cs:85-87`) — the app dir, not the project dir.
- React side: `ToolHost.jsx` maps ids to bodies via `REAL_TOOL_BODIES`; manifest-only tools
  fall back to `ToolPlaceholder`. The closest existing modal pattern is the prefab
  Make/Load dialog in `HierarchyTool.jsx:326-560` (`.hierarchy-modal-*` styles).
- `Engine.Frontend/README.md` (the "Create Tool wizard … design only" line) becomes stale
  once this lands — update it in the same change.

## Phase 1 — Per-project tools directory (backend foundation)

1. **`ToolRegistry` gains updatable search dirs.** Add
   `SetProjectDirectories(IEnumerable<string>)` (full-path, validate, then `Reload()`); keep
   the existing constructor signature (built-ins + initial dirs) so current tests are
   untouched (`Editor.Backend/Tools/ToolRegistry.cs:13`).
2. **Wire into the project lifecycle.** In `EditorBackendHost.HandleProjectOpened`
   (`Engine.Frontend/Host/EditorBackendHost.cs:246`, `project.RootPath` in use at `:321`),
   call `Tools.SetProjectDirectories([Path.Combine(project.RootPath, "Tools")])`. On project
   close / return to launcher state, reset to empty so built-ins-only is the baseline.
3. **Merge safety stays as-is.** `Reload()` publishes only if all dirs load cleanly, and
   built-ins win id collisions, so a broken user manifest cannot break the editor.
4. **Id rule for the wizard:** a project tool may not reuse a built-in id (rejected at
   create time). Overriding built-ins via hand-written manifests remains possible but is not
   the wizard's job.

Phase 1 is independently useful and testable; land it first.

## Phase 2 — Backend: `tools.create`

1. New `ToolCreationService` in `Editor.Backend/Tools/` + a `tools.create` command
   registered in `ToolCommands.Register` (`Editor.Backend/Tools/ToolCommands.cs:25`),
   permission `tools:manage`, `requiresEditorMode: true` (matches `tools.open`).
2. Input DTO: `id` (slug `[a-z0-9-]`, unique vs built-ins + project), `title`, `icon?`,
   `menu?`, `dock`, `surface` (`declarative` | `react`), `views[]` (declarative only, kinds
   limited to the supported set), `defaultVisible?`, `defaultGeometry?`.
3. Validation mirrors `ToolManifestLoader` rules exactly so the written manifest always
   round-trips through the normal load path.
4. Writes `<project>/Tools/<id>/tool.json` (inline views, single-file bundle like the
   built-ins) plus a stub `README.md` documenting the extension path; then reloads the
   registry and emits a `ToolManifestsChanged` event.

## Phase 3 — Frontend: wizard UI (React host)

1. New `CreateToolWizard.jsx` following the `HierarchyTool.jsx:326-560` modal pattern
   (overlay + Escape handling + `styles.css` additions in the `.hierarchy-modal-*` style
   family).
   **Shipped correction:** the wizard opens as a normal tool window instead — the
   built-in `tool-wizard` bundle (`Engine.Frontend/tools/builtins/tool-wizard/tool.json`,
   react surface, `defaultVisible: false`) is opened by the New Tool button with
   `tools.open`, routed by `ToolHost.jsx`'s `REAL_TOOL_BODIES`, and closes itself
   with `tools.close` after a successful create + open.
2. Steps:
   1. **Identity** — id/title/menu with live uniqueness check.
   2. **Surface & dock** — declarative vs react placeholder.
   3. **Views builder** — declarative only; pick view kinds and basic props (keep v1
      minimal; arbitrary props can be hand-edited in `tool.json` later).
   4. **Review** — JSON preview → `tools.create` → `tools.open`.
3. Entry point: "New Tool…" button in the tool strip/menu in `EditorShell.jsx` (near the
   `tools.open` send at `:165`), disabled outside editor mode.
4. `react`-surface tools render via `ToolPlaceholder` until a component is added to
   `REAL_TOOL_BODIES` in `ToolHost.jsx:23` — the stub README documents that promotion path
   (add the component, flip `surface` to `"react"`, list commands/permissions; no backend
   changes needed).

## Phase 4 — Verification

1. `Editor.Backend.Tests`: `tools.create` validation (duplicate id, bad slug, invalid view
   kind, built-in id reuse, unwritable directory); registry reload after create; project-dir
   reset on project close.
2. `Engine.Frontend.Tests`: a created manifest passes the existing manifest-load contract
   (same approach as `BuiltInToolManifestTests.cs:305`).
3. Doc touch-up: the stale "design only" line in `Engine.Frontend/README.md`, plus a pointer
   from `docs/08-react-editor-boundary.md` if the wizard adds new command/DTO surface.
