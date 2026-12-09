# Create Tool wizard

Built-in React tool that writes a manifest-first project tool through
`tools.create` and opens it with `tools.open` (declarative tools render
immediately, react tools render the ToolPlaceholder until a body is added in
code). It opens as a normal tool window from the shell's `New Tool…` button —
not a modal — and closes itself with `tools.close` after a successful create.
No codegen, no contributes.

The React body lives in `frontend/src/components/CreateToolWizard.jsx` and is
routed by the stable id `tool-wizard`. This folder is a normal tool bundle:
copy it with its `tool.json` into a project's `Tools/` directory, change `id`
and `title`, then run `tools.reload`.

## Manifest

- `id`: `tool-wizard`
- `apiVersion`: `1`
- `surface`: `react` (the four-step flow needs custom interaction)
- `dock`: `center`
- `permissions`: `tools:read`, `tools:manage`

## Commands used

- `tools.list` — live uniqueness check of the candidate id against every tool the backend knows (built-ins plus loaded project tools)
- `tools.create` — writes `Tools/<id>/tool.json` under the open project, then reloads the registry and emits `ToolManifestsChanged`
- `tools.open` — opens the created tool window
- `tools.close` — closes the wizard window itself after a successful create + open

## Events consumed

- `CommandFailed` — existing failure event; the body shows its message in a scoped alert
