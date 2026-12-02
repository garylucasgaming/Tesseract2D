# Assets tool

Built-in React tool for Alpha closeout asset browsing. It is a normal tool bundle,
not a privileged panel: copy this folder with its `tool.json` into a project's
`Tools/` directory, change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `assets`
- `apiVersion`: `1`
- `surface`: `react`
- `dock`: `center`
- `defaultVisible`: `false`
- `permissions`: `files:read`, `files:write`, `scene:write`

## Explorer behavior

The tool has one primary tree containing folders and file leaves, clickable
breadcrumbs, and a metadata preview. Folders expand through `files.list`;
double-clicking a folder or file opens it. Double-clicking a `.scene` calls
`scene.activate` so the Hierarchy tool follows the activation; other files call
`files.open` and use the operating system shell. Right-click any tree entry for
`New Folder`, `Open folder location`, the `New C#` template group, `New Font`,
`Rename`, `Delete`, `Open`, and `Reveal in Explorer`. Icons are
authored inline SVGs derived from kind and extension; no file bytes are read to
draw them.

**Import (A19):** drag files from Explorer anywhere into the browser to import
them into the browsed folder, or onto a folder row to import there. Content is
read in the webview and sent as base64 to `files.import`; name collisions
auto-rename (`name (2).ext`) and the imported file is auto-selected. One file
caps at 64 MB; folder drops are not supported (drop individual files).

## Commands declared by the manifest

- `files.list` — list project-relative entries and content-root labels for the
  selected folder.
- `files.createFolder` — create a folder under a canonical project-relative path.
- `files.createFile` — create a file under a canonical project-relative path
  (backend primitive; no UI item in Alpha — import supersedes it).
- `files.createScript` — create one C#/font template file (context-menu "New C#"
  items and "New Font"; A25).
- `files.delete` — send a file or folder to the recycle-bin abstraction.
- `files.rename` — rename a file or folder within its parent directory.
- `files.open` — shell-open a project file through the operating system.
- `files.reveal` - reveal a project entry or its containing folder in File
  Explorer (context-menu `Reveal in Explorer` / `Open folder location`; the A22
  pass removed the toolbar button in favor of the context items).
- `files.import` — write dropped-file bytes (base64) under a project-relative
  path with collision auto-rename.
- `files.preview` — read-only preview: images (PNG/JPEG) return a CSP-safe data
  URL, text-family files return their content (256 KB cap), everything else
  reports `unsupported`.
- `assets.pendingNavigate` — consumed on mount: another tool's
  `assets.navigate` request that fired before this window opened is fetched
  here, so cross-tool navigation works even when the browser was closed. The
  pending target expires after ~15 seconds and is cleared when the project
  changes, so a stale request cannot hijack an unrelated later window open.
- `scene.activate` — activate a `.scene` file so Hierarchy follows it.

All paths are project-relative; rooted paths, `.`/`..` segments, and reparse
points are rejected before any filesystem write or process launch.

## Events consumed

- `ProjectFilesChanged`
- `CommandFailed`

## Alpha closeout behavior

This tool is **Alpha closeout, not WinForms parity**. The frozen WinForms project
explorer is a generic project file tree; there is no true WinForms assets browser
with content-root filtering and metadata preview. The study is recorded in
`.superpowers/sdd/phase5-6-alpha-completion/task-11-winforms-study.md`.

The preview pane renders **images** (PNG/JPEG via magic-byte-verified data
URLs) and **text-family** files (`.cs`, `.scene`, `.data`, `.json`, `.yml`,
`.txt`, `.spritefont`, `.prefab`, `.sprsheet`, `.tmpl`, 256 KB cap). Audio,
video, and binary content show metadata only — this tool does not edit
`.mgcb`, run content builds, or access private backend paths.
