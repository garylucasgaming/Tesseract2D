# Console tool

Built-in React tool for the editor log. It is a normal tool bundle, not a privileged
panel: copy this folder with its `tool.json` into a project's `Tools/` directory,
change `id` and `title`, then run `tools.reload`.

## Manifest

- `id`: `console`
- `apiVersion`: `1`
- `surface`: `react` (search, level filtering, and live updates need custom interaction)

The React body lives in `frontend/src/components/ConsoleTool.jsx` and is routed by the
stable `console` id. There are no declarative `views` or `views.json`; the manifest
only declares the commands and events that the React body actually uses.

## Commands used

- `log.replay` — read-only snapshot of the buffered log; emits no events
- `console.exec` — runs a command through the backend console bridge
- `console.setEnabled` — enables/disables the runtime console row
- `console.status` — reads the runtime console row state

## Events consumed

- `LogEntryReceived` — live log entries appended after replay
- `CommandFailed` — declared by the tool convention; the console body does not call commands other than replay

`log.replay` is a public backend command listed by `command.describe`, so this bundle
needs no private path. The React console keeps the managed 500-line cap, applies
case-insensitive search across message/source/category, composes it with an
`All / Info / Warning / Error / Print` level filter, and shows an empty state when
nothing matches. No new command is introduced and React never reads log files directly.
