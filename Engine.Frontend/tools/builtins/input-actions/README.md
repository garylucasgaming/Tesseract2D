# Input Actions tool

Built-in React tool for editor-owned input-action metadata. It stores project-local
configuration in `Content/InputActions.json`; it does **not** change engine input
semantics, gizmo behavior, or gameplay bindings. This is an Alpha closeout tool,
not WinForms parity: WinForms has no action-mapping UI or config to mirror.

The React body lives in `frontend/src/components/InputActionsTool.jsx` and is routed
by the stable id `input-actions`. Open it directly with `?id=input-actions` or from
`Window/Input Actions`. No `views.json` is required because the surface is React.
This folder is a normal tool bundle: copy it with its `tool.json` into a project's
`Tools/` directory, change `id` and `title`, then run `tools.reload`.

## Commands used

- `input.actions.list` — list DTO actions, bindings, scopes, and the project-relative config path
- `input.action.set` — update one existing action/binding/scope pair; no add or delete
- `input.actions.save` — write the stable version-1 JSON config and verify a disk round-trip

## Events consumed

- `CommandFailed` — existing failure event; the React surface shows its message in a scoped alert

## Defaults and validation

Missing configs seed four editor metadata defaults: `Translate=D1`, `Scale=D2`,
`Size=D3`, `TilePaint=D4`, all scope `Editor`. There are no gameplay defaults.
Bindings are validated against MonoGame `Keys` enum names; unknown names and
unknown scopes fail with readable errors. A duplicate is the same binding in the
same scope; the same binding may exist in `Editor` and `Gameplay`. Rooted or
traversal config paths are rejected.
