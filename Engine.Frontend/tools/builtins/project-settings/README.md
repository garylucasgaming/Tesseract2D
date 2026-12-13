# Project Settings tool

Shell-owned built-in tool for editing the project manifest
(`Content/ProjectManifest.db`) through the editor instead of hand-editing the
YAML/JSON file. It reuses the existing session/manifest persistence: the
backend commands project the loaded manifest into a DTO and save goes through
`EditorSceneSession.SaveProjectManifest`, which keeps the pinned
`ProjectManifest.FormatVersion` stamp via `ProjectManifestSerializer`.

## Manifest

- `id`: `project-settings`
- `apiVersion`: `1`
- `surface`: `react` (form editing with local draft state)
- `defaultVisible`: `false`
- `category`: `Utilities`

The shell routes the stable `project-settings` id to the React project settings
body. There are no declarative `views` or `views.json`; this `tool.json` only
declares the commands and events the tool body uses. Do not copy this folder
into a project's `Tools/` directory as a project-local tool; the shell owns
this built-in window.

## Commands used

- `project.manifest.get` — read the current project settings projection from
  the loaded manifest (name, startup scene, read-only last-used scene and
  registered scenes, target platforms, rendering backend and target
  resolution, simple editor prefs, audio settings, content roots)
- `project.manifest.save` — save the edited projection back onto the loaded
  manifest and persist it to `Content/ProjectManifest.db`. The save is a
  load-modify-save of the full manifest: fields the tool does not expose
  (`AssetRegistry`, `Editor.PanelState`, `Version`, `EngineVersion`) and
  backend-owned fields (`LastUsedScene`, `RegisteredScenes`) are never touched,
  and `Normalize()` runs on write.

## Events consumed

- `ProjectSettingsChanged` — emitted by `project.manifest.save` (and by the
  existing `project.rendering.set` command) so other tool windows can refresh
  project-derived state.

The tool body edits a local draft and only `project.manifest.save` persists
anything. All permissions (`project:read`, `project:manage`) are declared in
the manifest and mapped to backend commands.

## Window placement

`project-settings` is a built-in manifest tool but not one of the twelve
workspace ids in `BuiltInToolIds.All`, so it does not reopen at startup.
Its window placement still persists: the host seeds the persisted-tool gate
with every loaded built-in manifest id, so the last closed position/size is
restored the next time the tool is opened
(`Editor.Backend/Settings/UserSettingsService.cs`, `Editor.Backend/Tools/ToolSession.cs`).
Clicking the tool window header sends a `window-control` `raise` gesture that
lifts the window above sibling tool windows; DOM content can never overlay a
native window.
