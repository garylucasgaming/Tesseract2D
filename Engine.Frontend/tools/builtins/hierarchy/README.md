# Hierarchy tool

Example built-in bundle for the active scene entity tree. It is a normal tool bundle,
not a privileged panel: copy this folder into a project's `Tools/` directory, change
`id`, `title`, and `views`, then run `tools.reload`.

## Manifest

- `id`: `hierarchy`
- `apiVersion`: `1`
- `surface`: `declarative` (`views` are declared inline in `tool.json`)
- `dock`: `left`
- `permissions`: `scene:read`, `scene:write`, `selection:read`, `selection:write`, `settings:read`, `settings:manage`, `files:read`, `files:write` (the icon commands need the settings permissions; the prefab commands need the file permissions)

## Commands used

- `hierarchy.refresh`
- `scene.list`
- `scene.activate`
- `scene.save`
- `selection.set`
- `entity.add`
- `entity.delete`
- `entity.reparent`
- `entity.reorder`
- `entity.rename`
- `entity.icon.get`
- `entity.icon.set`
- `prefab.list`
- `prefab.create`
- `prefab.instantiate`

## Events consumed

- `SceneHierarchyChanged`
- `ActiveSceneChanged`
- `SelectionChanged`
- `CommandFailed`
- `SettingsChanged`

All fifteen commands are public backend commands listed by `command.describe`; this
bundle needs no private path. `views.json` declares edit views as metadata for the
declarative tool future renderer; the React `HierarchyTool` renders the live controls
through these same commands.
