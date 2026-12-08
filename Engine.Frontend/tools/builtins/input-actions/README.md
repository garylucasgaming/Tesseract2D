# Input Actions tool

Built-in React tool for the engine's runtime input system. It edits the engine's
actual binding file `Content/GameplayInput.inputactions` (YAML v2 device-typed
bindings, written through the engine serializer; legacy v1 files load and are
upgraded on first save) and reads/clears the user override profile at
`Config/InputActionOverrides.yaml`. It does not change editor hotkeys or gizmo
behavior; those stay hardcoded in the editor shell.

The React body lives in `frontend/src/components/InputActionsTool.jsx` and is routed
by the stable id `input-actions`. Open it directly with `?id=input-actions` or from
`Window/Input Actions`. No `views.json` is required because the surface is React.
This folder is a normal tool bundle: copy it with its `tool.json` into a project's
`Tools/` directory, change `id` and `title`, then run `tools.reload`.

## Commands used

- `input.actions.list` — list the runtime action map: actions (type, deadzone, invert, sensitivity), device-grouped bindings with display labels, and cross-action binding conflicts
- `input.action.add` — add an empty action (Button by default)
- `input.action.remove` — remove an action
- `input.action.rename` — rename an action
- `input.action.setType` — switch an action between Button and Axis
- `input.action.setProperties` — set per-action deadzone, invert, and sensitivity
- `input.binding.add` — append a structured binding (device + code + sign + modifiers) to an action
- `input.binding.remove` — remove an exact structured binding from an action
- `input.overrides.get` — read the user override profile
- `input.overrides.clear` — clear one action's override or the whole profile
- `input.monitor.poll` — poll gamepad state, pressed actions, and listen-mode activity (gamepads are read backend-side; the webview cannot see them)

Every mutating command writes the map atomically and re-reads it from disk to
verify the round-trip.

## Events consumed

- `CommandFailed` — existing failure event; the React surface shows its message in a scoped alert

## Listen mode and validation

Keyboard and mouse bindings are captured in the webview via `keydown`/`mousedown`
and sent as structured DTOs; gamepad listening polls `input.monitor.poll` while
listen mode is active. Keyboard codes must be MonoGame `Keys` enum names, mouse
codes are `Left`/`Right`/`Middle`/`DeltaX`/`DeltaY`, and gamepad codes are
`Buttons` enum names, `Axis0`..`Axis3`, `TriggerLeft`, or `TriggerRight`.
Duplicate bindings are rejected; conflicts (the same binding on two actions) are
listed as warnings. Traversal or rooted `configPath` overrides are rejected.
