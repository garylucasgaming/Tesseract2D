# 20 — Pixel Art Tool Plan

Plan for a new built-in editor tool: a lightweight pixel art / sprite painter (`pixel-art`) for the React editor host. Status: **Plan (not implemented)**.

## 1. Context

- **Active editor:** React host (`Engine.Frontend` + `Editor.Backend`). WinForms (`Editor/`) is frozen — this tool does not touch it (the WinForms Pyxel import stub remains as-is).
- **Pattern to copy:** the `sprite-editor` built-in: `Engine.Frontend/tools/builtins/sprite-editor/` (`tool.json` + `README.md`) + `Engine.Frontend/frontend/src/components/SpriteEditorTool.jsx`, with backend commands in `Editor.Backend/Spritesheets/` registered in `Engine.Frontend/Host/EditorBackendHost.cs` (~line 149 block).
- **Asset flow:** a PNG written to `Content/Assets/Textures/` is picked up automatically by the `DynamicBuilder` auto-build on project open / `build.run`; no `.mgcb` work is needed. A spritesheet PNG + a `.sprsheet` YAML under `Content/Assets/Spritesheets/` binds directly to `SpriteComponent.SpriteSheetPath` and can be sliced in the existing SpriteEditor.
- **Export path already exists:** `files.import {relativePath, contentBase64}` (`Editor.Backend/Files/ProjectFileCommands.cs:163-174`) accepts any project-relative path, emits `ProjectFilesChanged`, and refreshes the Assets browser. Plain sprite export needs no new backend code; only the spritesheet path needs a new command (it also generates the `.sprsheet`).

## 2. Architecture decisions

| Decision | Choice | Rationale |
|---|---|---|
| Tool type | New built-in `pixel-art`, `surface: "react"`, `menu: "Window/Pixel Art"` | Sibling of `sprite-editor`; zero engine coupling |
| Canvas tech | Plain HTML `<canvas>` + React hooks (no new deps, no state store) | Repo uses plain JSX + `useState`; a pixel editor fits in one component |
| Document model | Ordered layer array; each layer = `W×H Uint32 RGBA` buffer + name + `visible` + `opacity` | Simple layers within "basic capabilities" budget |
| Single-sprite export | Reuse existing `files.import` with `relativePath: "Content/Assets/Textures/<name>.png"` | `MutatesScene: false`, emits `ProjectFilesChanged`; already CSP-safe base64 flow |
| Spritesheet export | New backend command `pixelart.saveSpritesheet` writes flattened PNG + generates `.sprsheet` via `SpritesheetSerializer` | One command makes the asset engine-usable immediately |
| Lospec palette import | New backend command `pixelart.importPalette {slugOrUrl}` using `HttpClient`; also accept pasted Lospec `.hex` text | Webview fetch may be CSP-blocked; C# fetch is reliable; `.hex` works offline |
| Editing state persistence | localStorage keyed by project (canvas, palette, unsaved pixels) | Keeps scope small; no new serialization format in Alpha |

Boundary rules that apply (see [08-react-editor-boundary.md](08-react-editor-boundary.md)): `Engine.Frontend` must not reference `Engine.Core`/`Engine.Content`; no engine types over the bridge (camelCase DTO records only); asset-file commands use `MutatesScene: false` and emit `ProjectFilesChanged`; handlers stay fast (synchronous Photino thread); use `ProjectLayout`/session root helpers, never hardcoded paths.

## 3. Feature scope

- **Document:** new-document dialog (presets 16/32/64/128 + custom W×H, max ~512).
- **Layers:** add, delete, duplicate, reorder (up/down), rename, visibility toggle, opacity slider, merge down, flatten. One active layer; painting/erase/fill/selection act on the active layer; eraser paints transparent (per-layer alpha); composite drawn bottom-up on checkerboard. No blend modes, groups, or multi-select.
- **Tools:** pencil, eraser, fill (flood), eyedropper; left-drag primary color, right-click secondary color.
- **Selection:** rectangular marquee on the active layer — select, move, cut/copy/paste, clear, deselect. Paste stamps onto the active layer on commit (no floating layer).
- **Colors & palette:** primary/secondary colors (reuse `ColorPicker.jsx`), palette strip with add/remove/reorder, palette importer (Lospec slug/URL, pasted `.hex`, local `.hex`/`.json` file), recent-palettes list in localStorage.
- **Undo/redo:** whole-document snapshot stack (all layer buffers, bounded ~30–50 entries), Ctrl+Z / Ctrl+Y.
- **Export:** single sprite (PNG via `files.import`) or spritesheet (whole canvas as horizontal frame strip with cell-grid overlay → flattened PNG + optional `.sprsheet` with auto slices via `pixelart.saveSpritesheet`).
- **Zoom/pan:** zoomable canvas, 1px grid toggle.

## 4. Implementation phases

1. **Tool shell & registration** — `tools/builtins/pixel-art/tool.json` + `README.md`; `PixelArtTool.jsx` mapped in `ToolHost.jsx` (~line 50); update `Engine.Frontend.Tests/BuiltInToolManifestTests.cs:17` (hardcoded id list) + new bundle contract test modeled on `AssetsBrowserBundleTests.cs`.
2. **Canvas core + layer data model** — display canvas, zoom/pan, checkerboard, layer buffers, new-document dialog (single-layer default).
3. **Layers panel** — add/delete/duplicate/reorder/rename/visibility/opacity/merge down/flatten.
4. **Drawing tools** — pencil/eraser/fill/eyedropper, primary/secondary colors, palette strip, undo/redo snapshot stack.
5. **Selection** — marquee, move, cut/copy/paste/clear on the active layer.
6. **Backend commands** — new `Editor.Backend/PixelArt/` folder: `PixelArtCommands.Register(...)` + `PixelArtToolService` wired in `EditorBackendHost.cs`; `pixelart.saveSpritesheet` (PNG into `Content/Assets/Textures/`, `.sprsheet` with auto slices into `Content/Assets/Spritesheets/`, `ProjectFilesChanged`) and `pixelart.importPalette` (Lospec JSON / `.hex` parsing, plain DTOs).
7. **Export UI** — single sprite and spritesheet dialogs with live cell-grid preview.
8. **Palette importer UI** — Lospec fetch, `.hex` paste, local file import.
9. **Tests & verification** — source-contract + bundle tests (frontend tests are SSR render-smoke / source-contract only, never mount React); backend unit tests for Lospec/`.hex` parsing and `.sprsheet` DTOs; manual loop: draw → export → PNG in `Content/Assets/Textures/`, `.sprsheet` loads in SpriteEditor, Assets browser refreshes via `ProjectFilesChanged`.

## 5. Out of scope

Onion skinning, animation playback, blend modes, layer groups/multi-select, floating selection layers, transparency-tile tools, tilemap painting integration, autosave-to-disk source format, WinForms parity.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [03-projects-and-serialization.md](03-projects-and-serialization.md) · [08-react-editor-boundary.md](08-react-editor-boundary.md) · [09-build-and-content.md](09-build-and-content.md)
