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
`New Folder`, `New File`, `Rename`, `Delete`, `Open`, `Reveal in Explorer`, and the
C# template items below. Icons are authored inline SVGs derived from kind and
extension; no file bytes are read to draw them.

## Commands declared by the manifest

- `files.list` — list project-relative entries and content-root labels for the
  selected folder.
- `files.createFolder` — create a folder under a canonical project-relative path.
- `files.createFile` — create a file under a canonical project-relative path.
- `files.delete` — send a file or folder to the recycle-bin abstraction.
- `files.rename` — rename a file or folder within its parent directory.
- `files.open` — shell-open a project file through the operating system.
- `files.reveal` — reveal a project entry in File Explorer.
- `files.createTemplate` — create a C# `Component`, `DataComponent`,
  `SystemComponent`, `Manager`, or `Script` from an embedded, validated template.
- `scene.activate` — activate a `.scene` file so Hierarchy follows it.

The template context menu labels are `New C# Component`, `New C# Data Component`,
`New C# System Component`, `New C# Manager`, and `New C# Script`. Only a valid C#
class name is substituted; duplicates and unsafe destinations are rejected.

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

The preview pane is **metadata-only**: it shows `Name`, `Path`, `Kind`, and
`ContentRoot`, plus an explicit limitation that Alpha has no public file-content read command.
It does not read file bytes, render text/image content, or claim a
source file is built XNB content. This tool does not edit `.mgcb`,
run content builds, or access private backend paths.
