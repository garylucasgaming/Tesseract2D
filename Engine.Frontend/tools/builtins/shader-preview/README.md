# ShaderPreview tool

Built-in tool window for previewing compiled `.fx` effects: it renders the
selected effect over a built-in checker pattern (or an optional project
texture) on a fullscreen quad and shows the captured frame. It is a normal
tool bundle: copy this folder with its `tool.json` into a project's `Tools/`
directory, change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `shader-preview`
- `apiVersion`: `1`
- `surface`: `react` (the picker, parameter editing, and preview image need a
  custom body)
- `dock`: `center`
- `permissions`: `files:read` (the preview only reads content; the reload
  command rebuilds through the content build service)

## Commands used

- `shader.preview.render`
- `shader.reloadEffects`
- `assets.keys`
- `command.describe`
- `tools.reload`

## Events consumed

- `ShaderEffectsReloaded`
- `ProjectFilesChanged`
- `CommandFailed`

The preview renders the same way the live scene applies effects: a
SpriteBatch fullscreen draw with the compiled effect, its `Color` and
`Strength` parameters mapped from the ShaderComponent parameter surface. Use
`shader.preview.render` with `effectKey` (an `assets.keys { assetType:
'effect' }` key), optional `inputTextureKey` (a texture asset key drawn
instead of the checker), and optional `color` (RGBA floats) / `strength`
(0–1) parameters. `shader.reloadEffects` rebuilds project content and queues
fresh effect loads on live ShaderComponents; the backend watcher triggers it
automatically when an `.fx` under `Assets/Effects` changes, and it emits
`ShaderEffectsReloaded` so the preview re-renders. Rendering happens on a
host-owned headless GraphicsDevice; when no project is open or the compiled
effect is missing, the command reports an issue instead of an image.
