# AI Setup tool (built-in)

Installs and wires the AI helpers (MCP/CLI) for the open project. **Set Up AI Tools**
in the EDITOR actions strip opens this window (it is also on the `Window/AI Setup`
menu). Copy this folder with its `tool.json` into a project's `Tools/` directory
and change `id` and `title` to make a project-local variant.

## Behavior

- **Auto-run**: the tool body dispatches `ai.setup` once on first mount, so
  opening the window is the whole flow; a busy label replaces the run button
  while the command is in flight (re-runs stay disabled until it settles).
- **Re-run**: the run button stays available after the first run. `ai.setup` is
  idempotent — it re-writes the integration files and re-runs the doctor, so
  "Re-run Setup" repairs a project whose files were deleted or edited by hand.
- **Result**: the window shows the success/failure line, the CLI source and
  installed path with an on-PATH indicator, the doctor's ran/ok verdict and
  message, the written-file list, and the backend's manual next steps. Bridge
  failures surface in the tool's error area, never in a modal (the viewport
  renders under modals, so the result lives in this tool window).

## Commands used

- `ai.setup` — install/wire the MCP/CLI helpers for the open project; accepts
  `{ skipDoctor?: bool }` and returns
  `{ success, cliSource, cliInstalledPath, cliOnPath, filesWritten[], doctor{ran, ok, message}, nextSteps }`.

## Events

- (none) — the setup is a single request/response command; it emits no events.
